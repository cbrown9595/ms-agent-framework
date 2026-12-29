using System.ComponentModel.DataAnnotations;

namespace PizzaChat.Agent;

/// <summary>Settings for the agent, bound from the "Agent" configuration section.</summary>
public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    [Required]
    public string Model { get; set; } = "claude-haiku-5-5";

    /// <summary>
    /// Claude API key. Keep it in appsettings.json, which git ignores, never in a checked-in file.
    /// When empty, the client looks at ANTHROPIC_API_KEY or an <c>ant auth login</c> profile.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>The longest reply the model may write, in tokens.</summary>
    [Range(256, 128000)]
    public int MaxOutputTokens { get; set; } = 4096;

    /// <summary>
    /// Lets the model reason before answering, at a little more cost per message. On by default: without it
    /// the model did its reasoning in the reply, and guessed sizes the customer had not given.
    /// </summary>
    public bool Think { get; set; } = true;

    [Range(10, 3600)]
    public int TimeoutSeconds { get; set; } = 600;

    /// <summary>Stops a model that keeps calling tools.</summary>
    [Range(1, 50)]
    public int MaxToolIterations { get; set; } = 8;

    [Range(1, 100_000)]
    public int MaxMessageLength { get; set; } = 1000;

    /// <summary>How many messages one chat may send in a minute.</summary>
    [Range(1, 10_000)]
    public int MessagesPerMinute { get; set; } = 20;

    /// <summary>How many messages all chats together may send in a minute, which caps what the model can cost.</summary>
    [Range(1, 100_000)]
    public int TotalMessagesPerMinute { get; set; } = 200;

    /// <summary>Saved chats, which hold names and phone numbers, are deleted this long after their last message.</summary>
    [Range(1, 3650)]
    public int ChatRetentionDays { get; set; } = 30;

    /// <summary>History is compacted above this many tokens.</summary>
    [Range(500, 262144)]
    public int CompactionTokenThreshold { get; set; } = 6000;

    /// <summary>Reuses a stored model response when the whole request is identical.</summary>
    public bool CacheResponses { get; set; } = true;

    /// <summary>Replies that approve a waiting order. Anything else leaves it unplaced.</summary>
    public IList<string> ConfirmationWords { get; } = [];

    public static IReadOnlyList<string> DefaultConfirmationWords { get; } = ["yes", "yes please"];
}
