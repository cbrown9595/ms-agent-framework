using Microsoft.EntityFrameworkCore;
using PizzaChat.Domain;

namespace PizzaChat.Agent.Conversation;

public interface IChatSessionStore
{
    Task<string?> LoadAsync(string conversationId, CancellationToken cancellationToken = default);

    Task SaveAsync(string conversationId, string json, CancellationToken cancellationToken = default);

    /// <summary>Deletes chats not used for this long. Returns how many.</summary>
    Task<int> DeleteOlderThanAsync(TimeSpan age, CancellationToken cancellationToken = default);
}

/// <summary>Keeps serialized agent sessions in the database.</summary>
public sealed class DbChatSessionStore(IDbContextFactory<PizzaDbContext> dbFactory, TimeProvider clock)
    : IChatSessionStore
{
    public async Task<string?> LoadAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var record = await db.ChatSessions.FindAsync([conversationId], cancellationToken);
        return record?.Json;
    }

    public async Task SaveAsync(string conversationId, string json, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var record = await db.ChatSessions.FindAsync([conversationId], cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;

        if (record is null)
        {
            db.ChatSessions.Add(new ChatSessionRecord { Id = conversationId, Json = json, UpdatedUtc = now });
        }
        else
        {
            record.Json = json;
            record.UpdatedUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> DeleteOlderThanAsync(TimeSpan age, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var oldest = clock.GetUtcNow().UtcDateTime - age;
        return await db.ChatSessions.Where(s => s.UpdatedUtc < oldest).ExecuteDeleteAsync(cancellationToken);
    }
}
