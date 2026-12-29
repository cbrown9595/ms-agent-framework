using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using PizzaChat.Agent.Ordering;

namespace PizzaChat.Agent.Middleware;

/// <summary>
/// Chat client middleware for a model that adds items and places the order in one response. MAF asks for
/// approval before running any call of such a response, so the customer could not be shown the finished
/// order. This holds place_order back, lets the other calls run, then returns it without asking the model
/// again. It changes only the order of the model's own calls.
/// </summary>
/// <remarks>
/// It keeps no state of its own, because one instance serves every conversation: the held call travels
/// with a sibling call in the request's messages.
/// </remarks>
internal sealed class ApprovalLastChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    private const string HeldCall = "PizzaChat.HeldCall";

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var conversation = messages as IReadOnlyList<ChatMessage> ?? [.. messages];

        if (Release(conversation) is { } held)
        {
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, [held]));
        }

        var response = await base.GetResponseAsync(conversation, options, cancellationToken);
        Hold(response.Messages.Select(m => m.Contents));
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var conversation = messages as IReadOnlyList<ChatMessage> ?? [.. messages];

        if (Release(conversation) is { } held)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, [held]);
            yield break;
        }

        // Text is passed on as it arrives. Tool calls wait until it is known which ones were made.
        var withCalls = new List<ChatResponseUpdate>();

        await foreach (var update in base.GetStreamingResponseAsync(conversation, options, cancellationToken))
        {
            if (withCalls.Count == 0 && !update.Contents.OfType<FunctionCallContent>().Any())
            {
                yield return update;
            }
            else
            {
                withCalls.Add(update);
            }
        }

        Hold(withCalls.Select(u => u.Contents));

        foreach (var update in withCalls)
        {
            yield return update;
        }
    }

    private static void Hold(IEnumerable<IList<AIContent>> contentLists)
    {
        var lists = contentLists.ToList();
        var calls = lists.SelectMany(l => l).OfType<FunctionCallContent>().ToList();
        var placeOrder = calls.FirstOrDefault(c => c.Name == ToolNames.PlaceOrder);
        var sibling = calls.FirstOrDefault(c => c.Name != ToolNames.PlaceOrder);

        if (placeOrder is null || sibling is null)
        {
            return;
        }

        lists.First(l => l.Contains(placeOrder)).Remove(placeOrder);
        (sibling.AdditionalProperties ??= [])[HeldCall] = placeOrder;
    }

    /// <summary>
    /// The held call, once the other calls have their results. It is dropped if any of them was refused,
    /// so the model deals with that first.
    /// </summary>
    private static FunctionCallContent? Release(IReadOnlyList<ChatMessage> conversation)
    {
        if (conversation is not [.., var last] || last.Role != ChatRole.Tool)
        {
            return null;
        }

        var turn = conversation.Reverse().TakeWhile(m => m.Role != ChatRole.User).ToList();
        var sibling = turn
            .SelectMany(m => m.Contents)
            .OfType<FunctionCallContent>()
            .FirstOrDefault(c => c.AdditionalProperties?.ContainsKey(HeldCall) == true);

        if (sibling?.AdditionalProperties?[HeldCall] is not FunctionCallContent held)
        {
            return null;
        }

        sibling.AdditionalProperties.Remove(HeldCall);

        var refused = turn
            .SelectMany(m => m.Contents)
            .OfType<FunctionResultContent>()
            .Any(r => r.Result?.ToString()?.StartsWith(ToolReplies.Refused, StringComparison.Ordinal) == true);

        return refused ? null : held;
    }
}
