using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PizzaChat.Agent.Conversation;

/// <summary>Deletes old saved chats once a day, starting when the application does. Orders are kept.</summary>
public sealed partial class ChatCleanupService(
    IChatSessionStore store,
    IOptions<AgentOptions> options,
    TimeProvider clock,
    ILogger<ChatCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1), clock);

        do
        {
            try
            {
                var deleted = await store.DeleteOlderThanAsync(
                    TimeSpan.FromDays(options.Value.ChatRetentionDays), stoppingToken);
                LogDeleted(logger, deleted);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A failed cleanup must not stop the application. It runs again tomorrow.
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(LogLevel.Information, "Deleted {Count} old chats")]
    private static partial void LogDeleted(ILogger logger, int count);

    [LoggerMessage(LogLevel.Error, "Could not delete old chats")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
