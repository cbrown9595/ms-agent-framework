using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PizzaChat.Agent.Middleware;
using PizzaChat.Agent.Ordering;
using PizzaChat.Domain;

namespace PizzaChat.Agent.Conversation;

/// <summary>
/// Runs one customer message through the agent: restores the session, answers any waiting tool
/// approval, streams the reply and saves the session.
/// </summary>
public sealed partial class OrderConversation(
    AIAgent agent,
    OrderingContextProvider ordering,
    IChatSessionStore store,
    IOrderService orders,
    IOptions<AgentOptions> options,
    ILogger<OrderConversation> logger) : IDisposable
{
    /// <summary>How often a message may be sent back to the model to correct an early place_order.</summary>
    private const int MaxCorrections = 3;

    /// <summary>Shown when a run ends with nothing for the customer, so that they are not left waiting.</summary>
    private const string NoReply = "Sorry, I did not get that done. Could you say it another way?";

    private const string TooFast = "Too many messages at once. Please wait a minute and try again.";

    // One message at a time per conversation, so two clicks cannot both act on the same cart.
    // A fixed set of locks shared by hash, so memory does not grow with the number of conversations.
    private readonly SemaphoreSlim[] _locks = [.. Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1))];

    // A limit for each chat, and one for all of them, since anyone can start a new chat.
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.CreateChained(
        PartitionedRateLimiter.Create<string, string>(id =>
            RateLimitPartition.GetFixedWindowLimiter(id, _ => PerMinute(options.Value.MessagesPerMinute))),
        PartitionedRateLimiter.Create<string, string>(_ =>
            RateLimitPartition.GetFixedWindowLimiter("all", _ => PerMinute(options.Value.TotalMessagesPerMinute))));

    public async Task<ConversationSnapshot> LoadAsync(
        string conversationId, CancellationToken cancellationToken = default)
    {
        var session = await RestoreAsync(conversationId, cancellationToken);

        var history = History(session);
        var shown = ordering.GetState(session).Shown.ToLookup(s => s.Position);
        var messages = new List<TranscriptMessage>();

        // As in the live chat, what the model says after a tool call replaces what it said before it.
        int? reply = null;
        var toolSinceReply = false;

        for (var position = 0; position <= history.Count; position++)
        {
            foreach (var entry in shown[position])
            {
                messages.Add(new TranscriptMessage(
                    entry.CustomerText is not null, entry.CustomerText ?? string.Empty, entry.Card));
                reply = null;
            }

            if (position == history.Count)
            {
                break;
            }

            var message = history[position];

            if (message.Role == ChatRole.User && !string.IsNullOrWhiteSpace(message.Text))
            {
                messages.Add(new TranscriptMessage(true, message.Text));
                reply = null;
            }
            else if (message.Role == ChatRole.Assistant && !string.IsNullOrWhiteSpace(message.Text))
            {
                if (reply is { } earlier && toolSinceReply)
                {
                    messages[earlier] = new TranscriptMessage(false, message.Text);
                }
                else
                {
                    reply = messages.Count;
                    messages.Add(new TranscriptMessage(false, message.Text));
                }

                toolSinceReply = false;
            }

            toolSinceReply |= message.Contents.Any(c => c is FunctionCallContent or ToolApprovalRequestContent);
        }

        return new ConversationSnapshot(messages);
    }

    public async IAsyncEnumerable<ChatEvent> SendAsync(
        string conversationId, string text, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        using var lease = _limiter.AttemptAcquire(conversationId);

        if (!lease.IsAcquired)
        {
            yield return new ChatEvent.ReplyText(TooFast);
            yield break;
        }

        var gate = _locks[(uint)conversationId.GetHashCode(StringComparison.Ordinal) % _locks.Length];
        await gate.WaitAsync(cancellationToken);

        try
        {
            var session = await RestoreAsync(conversationId, cancellationToken);

            try
            {
                await CatchUpWithSavedOrderAsync(session, cancellationToken);
                var answered = false;

                await foreach (var chatEvent in RunAsync(session, text.Trim(), cancellationToken))
                {
                    answered |= chatEvent is ChatEvent.ConfirmationNeeded or ChatEvent.OrderPlaced
                        || (chatEvent is ChatEvent.ReplyText piece && !string.IsNullOrWhiteSpace(piece.Text));
                    yield return chatEvent;
                }

                if (!answered)
                {
                    yield return new ChatEvent.ReplyText(NoReply);
                }
            }
            finally
            {
                // Saved even if the model failed halfway, because a tool may already have changed the order.
                await SaveAsync(conversationId, session);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async IAsyncEnumerable<ChatEvent> RunAsync(
        AgentSession session, string text, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var state = ordering.GetState(session);
        var offered = state.AwaitingConfirmation;
        var start = History(session).Count;
        var messages = OpeningMessages(state, text);
        var answered = state.PendingApprovals.Select(a => a.ToolCall.CallId).ToHashSet();
        var said = false;
        var toolSinceText = false;

        // A confirming reply is sent as an approval only, so it is kept here for a reload.
        if (messages is [{ Text.Length: 0 }])
        {
            state.Shown.Add(new ShownOutsideHistory(start, text, null));
            ordering.SaveState(session, state);
        }

        for (var attempt = 0; ; attempt++)
        {
            var approvals = new List<ToolApprovalRequestContent>();
            var refused = RefusedCalls(messages);

            var cartBefore = state.Cart.Lines.ToList();
            var placedBefore = state.PlacedOrderId;
            var refusedMessage = false;
            var finished = false;

            try
            {
                await foreach (var update in agent.RunStreamingAsync(
                    messages, session, cancellationToken: cancellationToken))
                {
                    refusedMessage |= update.AdditionalProperties?.ContainsKey(AgentMiddleware.RefusedMessage) == true;

                    foreach (var content in update.Contents)
                    {
                        toolSinceText |=
                            content is FunctionCallContent or FunctionResultContent or ToolApprovalRequestContent;

                        switch (content)
                        {
                            case ToolApprovalRequestContent approval:
                                approvals.Add(approval);
                                break;
                            // A refused call is echoed back too, but its tool never ran.
                            case FunctionCallContent call when !refused.Contains(call.CallId):
                                yield return new ChatEvent.ToolCalled(call.Name);
                                break;
                            case TextContent { Text.Length: > 0 } reply when update.Role != ChatRole.User:
                                // What the model wrote before a tool call is it thinking ahead, often the same
                                // question it asks afterwards. It stays only if nothing follows the call.
                                if (said && toolSinceText)
                                {
                                    yield return new ChatEvent.ReplyRestarted();
                                }

                                said = true;
                                toolSinceText = false;
                                yield return new ChatEvent.ReplyText(reply.Text);
                                break;
                        }
                    }
                }

                finished = true;
            }
            finally
            {
                if (!finished)
                {
                    RestoreCart(session, cartBefore, placedBefore);
                }
            }

            // The message was never given to the model, so a waiting order stays as it was.
            if (refusedMessage)
            {
                yield break;
            }

            if (messages is [_, var typed])
            {
                StoreAsSent(session, typed.Text, start, answered);
            }

            // Cleared only once the run has succeeded, so a failed run can be retried.
            state = ordering.GetState(session);
            state.PendingApprovals = approvals;
            state.AwaitingConfirmation = null;
            ordering.SaveState(session, state);

            // Judged by whether a receipt was shown, not by when the order was saved: if the model failed
            // right after saving, the next reply still shows it.
            if (offered is not null && state.PlacedOrderId is { } orderNumber
                && !state.Shown.Any(s => s.Card?.OrderNumber == orderNumber))
            {
                var receipt = offered with { OrderNumber = orderNumber };
                state.Shown.Add(new ShownOutsideHistory(start, null, receipt));
                ordering.SaveState(session, state);
                yield return new ChatEvent.OrderPlaced(receipt);
            }

            if (approvals.Count == 0)
            {
                yield break;
            }

            var (summary, problem) = Review(approvals, state, CustomerMessages(session));

            if (summary is not null)
            {
                state.AwaitingConfirmation = summary;
                state.ConfirmationKey = Guid.NewGuid();
                state.Shown.Add(new ShownOutsideHistory(History(session).Count, null, summary));
                ordering.SaveState(session, state);
                yield return new ChatEvent.ConfirmationNeeded(summary);
                yield break;
            }

            if (attempt == MaxCorrections)
            {
                LogGaveUp(logger, problem);
                yield break;
            }

            LogCorrection(logger, problem);

            // Calls that need no approval go ahead; the early or invalid order is refused with the reason.
            messages = [new ChatMessage(ChatRole.User,
            [
                .. approvals.Select(a => IsPlaceOrder(a)
                    ? a.CreateResponse(false, $"The order is NOT placed. {problem}")
                    : a.CreateResponse(true)),
            ])];
        }
    }

    private static FixedWindowRateLimiterOptions PerMinute(int messages) =>
        new() { PermitLimit = messages, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 };

    /// <summary>
    /// A run that fails leaves nothing in the history, so its changes to the cart are undone too: otherwise
    /// sending the message again would add the items twice. A saved order is not undone.
    /// </summary>
    private void RestoreCart(AgentSession session, List<CartLine> lines, int? placedBefore)
    {
        var state = ordering.GetState(session);

        if (state.PlacedOrderId != placedBefore)
        {
            return;
        }

        state.Cart.Lines.Clear();
        state.Cart.Lines.AddRange(lines);
        ordering.SaveState(session, state);
    }

    /// <summary>
    /// An order is saved before the session is. If the application stopped in between, the session still shows
    /// the order waiting. This brings it up to date, so that another yes cannot place a second order.
    /// </summary>
    private async Task CatchUpWithSavedOrderAsync(AgentSession session, CancellationToken cancellationToken)
    {
        var state = ordering.GetState(session);

        if (state.ConfirmationKey is { } key
            && await orders.FindByConfirmationAsync(key, cancellationToken) is { } order)
        {
            state.Cart.Clear();
            state.PlacedOrderId = order.Id;
            state.ConfirmationKey = null;
            ordering.SaveState(session, state);
        }
    }

    public void Dispose()
    {
        _limiter.Dispose();

        foreach (var gate in _locks)
        {
            gate.Dispose();
        }
    }

    private static HashSet<string> RefusedCalls(List<ChatMessage> messages) =>
        [.. messages.SelectMany(m => m.Contents)
            .OfType<ToolApprovalResponseContent>()
            .Where(response => !response.Approved)
            .Select(response => response.ToolCall)
            .OfType<FunctionCallContent>()
            .Select(call => call.CallId)];

    private List<ChatMessage> History(AgentSession session) =>
        agent.GetService<ChatClientAgent>()?.ChatHistoryProvider is InMemoryChatHistoryProvider history
            ? history.GetMessages(session)
            : [];

    /// <summary>
    /// When a message both answers a waiting call and says something new, the model receives the call, its
    /// result and then the message, but MAF stores the message first. The stored history is put in the order
    /// sent: Claude rejects a request whose earlier turns differ from what its thinking was written after.
    /// </summary>
    private void StoreAsSent(AgentSession session, string text, int start, HashSet<string> answered)
    {
        if (agent.GetService<ChatClientAgent>()?.ChatHistoryProvider is not InMemoryChatHistoryProvider provider)
        {
            return;
        }

        var history = provider.GetMessages(session);
        var from = history.FindIndex(start, m => m.Role == ChatRole.User && m.Text == text);

        if (from < 0)
        {
            return;
        }

        var to = from + 1;

        while (to < history.Count && history[to].Contents.All(content =>
            (content is FunctionCallContent call && answered.Contains(call.CallId))
            || (content is FunctionResultContent result && answered.Contains(result.CallId))))
        {
            to++;
        }

        var message = history[from];
        history.Insert(to, message);
        history.RemoveAt(from);
        provider.SetMessages(session, history);
    }

    private List<string> CustomerMessages(AgentSession session) =>
        [.. History(session).Where(m => m.Role == ChatRole.User && m.Text.Length > 0).Select(m => m.Text)];

    /// <summary>
    /// The messages that start a run. If a tool call is waiting, it is answered first: approved only
    /// when the customer was shown the order and replied with a confirmation word.
    /// </summary>
    private List<ChatMessage> OpeningMessages(OrderingState state, string text)
    {
        var message = new ChatMessage(ChatRole.User, text);

        if (state.PendingApprovals.Count == 0)
        {
            return [message];
        }

        var confirmed = state.AwaitingConfirmation is not null && IsConfirmation(text);

        // An empty cart means the order was already placed, or there is nothing to place. Letting the
        // call run is then safe, and it tells the model the truth instead of "rejected".
        var approve = confirmed || state.Cart.IsEmpty;

        var answers = new ChatMessage(ChatRole.User,
        [
            .. state.PendingApprovals.Select(a => a.CreateResponse(
                approve || !IsPlaceOrder(a),
                approve ? null : "The customer did not confirm. Do what their next message asks. If that changes "
                    + "the order, make the change and then call place_order again.")),
        ]);

        return confirmed ? [answers] : [answers, message];
    }

    private bool IsConfirmation(string text)
    {
        var words = options.Value.ConfirmationWords is { Count: > 0 } configured
            ? configured
            : [.. AgentOptions.DefaultConfirmationWords];

        var reply = string.Join(' ', text.Split([' ', ',', '.', '!'], StringSplitOptions.RemoveEmptyEntries));

        return words.Contains(reply, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decides whether the waiting calls can be put to the customer. The order is offered only when
    /// place_order is the one call waiting, so the summary cannot miss items added in the same reply.
    /// </summary>
    private static (OrderSummary? Summary, string Problem) Review(
        List<ToolApprovalRequestContent> approvals, OrderingState state, List<string> customerMessages)
    {
        if (approvals is not [{ ToolCall: FunctionCallContent call }] || call.Name != ToolNames.PlaceOrder)
        {
            return (null, "The items are added now, so do not add them again. Call place_order again now, with the "
                + "same details, so that the customer sees their order.");
        }

        var name = Argument(call, "customerName");
        var phone = Argument(call, "phoneNumber");

        if (OrderRules.Validate(name, phone, state.Cart) is { } problem)
        {
            return (null, problem);
        }

        var digits = PhoneNumber.Normalize(phone)!;

        if (OrderRules.CheckGivenByCustomer(name!, digits, customerMessages) is { } notGiven)
        {
            return (null, notGiven);
        }

        var summary = new OrderSummary(
            [.. state.Cart.Lines],
            state.Cart.Total,
            OrderRules.EstimateMinutes(state.Cart.Lines),
            name!.Trim(),
            PhoneNumber.Format(digits),
            bool.TryParse(Argument(call, "wantsTextAlert"), out var alert) ? alert : null);

        return (summary, string.Empty);
    }

    private static string? Argument(FunctionCallContent call, string name) =>
        call.Arguments is { } arguments && arguments.TryGetValue(name, out var value) ? value?.ToString() : null;

    private static bool IsPlaceOrder(ToolApprovalRequestContent approval) =>
        approval.ToolCall is FunctionCallContent { Name: ToolNames.PlaceOrder };

    private async Task<AgentSession> RestoreAsync(string conversationId, CancellationToken cancellationToken)
    {
        if (await store.LoadAsync(conversationId, cancellationToken) is not { } json)
        {
            return await agent.CreateSessionAsync(cancellationToken);
        }

        using var document = JsonDocument.Parse(json);
        return await agent.DeserializeSessionAsync(document.RootElement, cancellationToken: cancellationToken);
    }

    private async Task SaveAsync(string conversationId, AgentSession session)
    {
        // Not cancellable: losing the state of an order that was just placed would be worse than the wait.
        var json = await agent.SerializeSessionAsync(session, cancellationToken: CancellationToken.None);
        await store.SaveAsync(conversationId, json.GetRawText(), CancellationToken.None);
    }

    [LoggerMessage(LogLevel.Information, "Order not offered for confirmation yet: {Reason}")]
    private static partial void LogCorrection(ILogger logger, string reason);

    [LoggerMessage(LogLevel.Warning, "The model kept calling place_order too early: {Reason}")]
    private static partial void LogGaveUp(ILogger logger, string reason);
}
