using Microsoft.Extensions.AI;

namespace PizzaChat.Agent.Middleware;

/// <summary>
/// A thinking block is valid only behind the exact history it was written after. When compaction shortens
/// that history, every thinking block is left out of the request, which the API allows.
/// </summary>
internal sealed class ThinkingSafeReducer(IChatReducer inner) : IChatReducer
{
    public async Task<IEnumerable<ChatMessage>> ReduceAsync(
        IEnumerable<ChatMessage> messages, CancellationToken cancellationToken)
    {
        var original = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        List<ChatMessage> reduced = [.. await inner.ReduceAsync(original, cancellationToken)];

        return reduced.SequenceEqual(original)
            ? reduced
            : [.. reduced.Select(WithoutThinking).Where(m => m.Contents.Count > 0)];
    }

    // A copy, because the stored history keeps its blocks.
    private static ChatMessage WithoutThinking(ChatMessage message)
    {
        if (!message.Contents.Any(c => c is TextReasoningContent))
        {
            return message;
        }

        var copy = message.Clone();
        copy.Contents = [.. message.Contents.Where(c => c is not TextReasoningContent)];
        return copy;
    }
}
