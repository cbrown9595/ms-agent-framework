using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using PizzaChat.Agent.Ordering;

namespace PizzaChat.Agent.Middleware;

/// <summary>MAF middleware around agent runs and tool calls.</summary>
internal static partial class AgentMiddleware
{
    /// <summary>Marks a reply that refused a message without running the agent, so nothing else changes.</summary>
    public const string RefusedMessage = "PizzaChat.RefusedMessage";

    /// <summary>
    /// Run middleware: refuses an oversized message without calling the model, so it cannot push the
    /// instructions out of the model's context. It applies to every caller of the agent.
    /// </summary>
    public static AIAgentBuilder UseInputLimit(this AIAgentBuilder builder, int maxLength)
    {
        var refusal = $"That message is too long. Please keep it under {maxLength} characters.";

        bool TooLong(IEnumerable<ChatMessage> messages) =>
            messages.Any(m => m.Role == ChatRole.User && m.Text.Length > maxLength);

        return builder.Use(
            runFunc: (messages, session, options, agent, cancellationToken) => TooLong(messages)
                ? Task.FromResult(new AgentResponse(new ChatMessage(ChatRole.Assistant, refusal))
                {
                    AdditionalProperties = new() { [RefusedMessage] = true },
                })
                : agent.RunAsync(messages, session, options, cancellationToken),
            runStreamingFunc: (messages, session, options, agent, cancellationToken) => TooLong(messages)
                ? Refuse(refusal, cancellationToken)
                : agent.RunStreamingAsync(messages, session, options, cancellationToken));
    }

    /// <summary>Function middleware: records each tool call and how long it took.</summary>
    public static AIAgentBuilder UseToolLogging(this AIAgentBuilder builder, ILogger logger) =>
        builder.Use(async (agent, context, next, cancellationToken) =>
        {
            var started = Stopwatch.GetTimestamp();

            try
            {
                var result = await next(context, cancellationToken);

                // Arguments and results can hold names and phone numbers, so they are logged at Debug only.
                LogToolCall(logger, context.Function.Name, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    LogToolDetail(logger, context.Function.Name, string.Join(", ", context.Arguments), result);
                }

                return result;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogToolFailure(logger, exception, context.Function.Name);
                throw;
            }
        });

    /// <summary>
    /// Function middleware: a call identical to one already answered in this turn is not run again.
    /// Small models can otherwise repeat a tool until the iteration limit, or add the same item twice.
    /// </summary>
    public static AIAgentBuilder UseRepeatedCallGuard(this AIAgentBuilder builder) =>
        builder.Use((agent, context, next, cancellationToken) =>
            // place_order is left out: a refused attempt must be allowed to be made again.
            context.CallContent.Name != ToolNames.PlaceOrder && AlreadyAnswered(context)
                ? new ValueTask<object?>("You already did this and have the result. Do not call it again. "
                    + "Reply to the customer now.")
                : next(context, cancellationToken));

    private static bool AlreadyAnswered(FunctionInvocationContext context)
    {
        // Only this turn counts: everything after the last message the customer typed.
        var turn = context.Messages
            .Reverse()
            .TakeWhile(m => m.Role != ChatRole.User || m.Text.Length == 0)
            .SelectMany(m => m.Contents)
            .ToList();

        var answered = turn.OfType<FunctionResultContent>().Select(r => r.CallId).ToHashSet();
        var current = Signature(context.CallContent);

        return turn.OfType<FunctionCallContent>().Any(call =>
            call.CallId != context.CallContent.CallId
            && answered.Contains(call.CallId)
            && Signature(call) == current);
    }

    private static string Signature(FunctionCallContent call) =>
        call.Name + JsonSerializer.Serialize(
            (call.Arguments ?? new Dictionary<string, object?>()).OrderBy(a => a.Key, StringComparer.Ordinal),
            AIJsonUtilities.DefaultOptions);

    private static async IAsyncEnumerable<AgentResponseUpdate> Refuse(
        string text, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        yield return new AgentResponseUpdate(ChatRole.Assistant, text)
        {
            AdditionalProperties = new() { [RefusedMessage] = true },
        };
    }

    [LoggerMessage(LogLevel.Information, "Tool {Tool} ran in {Milliseconds:0} ms")]
    private static partial void LogToolCall(ILogger logger, string tool, double milliseconds);

    [LoggerMessage(LogLevel.Debug, "Tool {Tool} arguments: {Arguments}; result: {Result}")]
    private static partial void LogToolDetail(ILogger logger, string tool, string arguments, object? result);

    [LoggerMessage(LogLevel.Error, "Tool {Tool} failed")]
    private static partial void LogToolFailure(ILogger logger, Exception exception, string tool);
}
