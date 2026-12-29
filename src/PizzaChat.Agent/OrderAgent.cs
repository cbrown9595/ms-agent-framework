using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PizzaChat.Agent.Middleware;
using PizzaChat.Agent.Ordering;

namespace PizzaChat.Agent;

/// <summary>Assembles the MAF agent. This is the one place that shows how the pieces stack.</summary>
/// <remarks>
/// From the outside in: input limit, tool logging, the repeated-call guard and OpenTelemetry (agent
/// middleware), the chat client
/// agent with its function-calling loop, approval-last ordering of tool calls, history compaction, the
/// response cache, usage logging, and the model. The response cache is inside the tool loop on purpose: tools always run again, so a cached
/// model response can never stand in for reading or writing the database.
/// </remarks>
public static class OrderAgent
{
    public const string Name = "SliceHouseOrderAssistant";

    public const string TelemetrySource = "PizzaChat.Agent";

    public static AIAgent Create(
        IChatClient model,
        OrderingContextProvider ordering,
        IOptions<AgentOptions> options,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(ordering);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        var settings = options.Value;
        var client = model.AsBuilder();

        client.Use(inner => new ApprovalLastChatClient(inner));
        client.UseChatReducer(
            new ThinkingSafeReducer(CreateCompaction(settings.CompactionTokenThreshold).AsChatReducer()));

        if (settings.CacheResponses)
        {
            client.UseDistributedCache(
                new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));
        }

        client.Use(inner => new UsageLoggingChatClient(inner, loggerFactory.CreateLogger<UsageLoggingChatClient>()));

        var agent = new ChatClientAgent(
            client.Build(),
            new ChatClientAgentOptions
            {
                Name = Name,
                ChatOptions = new ChatOptions
                {
                    Instructions = ReadInstructions(),
                },
                ChatHistoryProvider = new InMemoryChatHistoryProvider(),
                AIContextProviders = [ordering],

                // By default MAF hides the other tool calls made beside one that needs approval, and runs
                // them after the answer. The customer would then confirm a summary that is missing items.
                DisableApprovalNotRequiredFunctionBypassing = true,
            },
            loggerFactory);

        var toolLoop = agent.ChatClient.GetService<FunctionInvokingChatClient>()
            ?? throw new InvalidOperationException("The agent has no function-calling loop.");
        toolLoop.MaximumIterationsPerRequest = settings.MaxToolIterations;

        return agent.AsBuilder()
            .UseInputLimit(settings.MaxMessageLength)
            .UseToolLogging(loggerFactory.CreateLogger(TelemetrySource))
            .UseRepeatedCallGuard()
            .UseOpenTelemetry(TelemetrySource)
            .Build();
    }

    /// <summary>
    /// Keeps a long conversation inside the model's context: first old tool results are collapsed,
    /// then, if that is not enough, the oldest turns are dropped. The stored history is not changed.
    /// </summary>
    /// <remarks>
    /// Applied as a chat reducer, not as MAF's CompactionProvider: in version 1.29 that provider, placed
    /// in the chat client pipeline, left the customer's first message out of the stored history.
    /// </remarks>
    private static PipelineCompactionStrategy CreateCompaction(int tokenThreshold) => new(
    [
        new ToolResultCompactionStrategy(CompactionTriggers.TokensExceed(tokenThreshold), minimumPreservedGroups: 4),
        new SlidingWindowCompactionStrategy(CompactionTriggers.TokensExceed(tokenThreshold), minimumPreservedTurns: 4),
    ]);

    private static string ReadInstructions()
    {
        using var stream = typeof(OrderAgent).Assembly.GetManifestResourceStream("Instructions.md")
            ?? throw new InvalidOperationException("The embedded instructions are missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
    }
}
