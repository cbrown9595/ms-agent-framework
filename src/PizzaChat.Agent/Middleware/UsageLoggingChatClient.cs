using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace PizzaChat.Agent.Middleware;

/// <summary>
/// Chat client middleware that logs what each real model call cost, including how many prompt tokens
/// came from the model's prompt cache. It sits beneath the response cache, so a response served from
/// that cache is not logged here.
/// </summary>
internal sealed partial class UsageLoggingChatClient(IChatClient inner, ILogger logger) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        Log(response.Usage, started);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        var usage = new UsageDetails();

        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            foreach (var content in update.Contents.OfType<UsageContent>())
            {
                usage.Add(content.Details);
            }

            yield return update;
        }

        Log(usage, started);
    }

    private void Log(UsageDetails? usage, long started) => LogUsage(
        logger,
        Stopwatch.GetElapsedTime(started).TotalSeconds,
        usage?.InputTokenCount,
        usage?.CachedInputTokenCount,
        usage?.OutputTokenCount);

    [LoggerMessage(LogLevel.Information,
        "Model call took {Seconds:0.0}s: {InputTokens} prompt tokens ({CachedTokens} from cache), {OutputTokens} output tokens")]
    private static partial void LogUsage(
        ILogger logger, double seconds, long? inputTokens, long? cachedTokens, long? outputTokens);
}
