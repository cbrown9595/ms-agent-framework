// Agent Framework features that have no real job in the ordering chat, shown on their own.
// Usage: dotnet run --project samples/PizzaChat.Samples -- <name | all>
using Microsoft.Extensions.Configuration;
using PizzaChat.Agent;
using PizzaChat.Samples;

if (args is [McpSample.ServerArgument])
{
    await McpSample.RunServerAsync();
    return 0;
}

// The same settings files as the web app; environment variables win.
var settings = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.Development.json", optional: true)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .Build()
    .GetSection(AgentOptions.SectionName)
    .Get<AgentOptions>() ?? new AgentOptions();

(string Name, string Description, Func<AgentOptions, Task> Run)[] samples =
[
    ("structured-output", "Turn free text into a typed object", AgentSamples.StructuredOutputAsync),
    ("agent-as-tool", "One agent calls another as a function", AgentSamples.AgentAsToolAsync),
    ("skills", "Instructions and resources the agent loads only when needed", AgentSamples.SkillsAsync),
    ("rag", "Search shop documents and answer from them", KnowledgeSamples.RagAsync),
    ("memory", "Remember a customer across conversations", KnowledgeSamples.MemoryAsync),
    ("mcp", "Use tools from a Model Context Protocol server", McpSample.RunAsync),
    ("sequential", "Agents in a pipeline", OrchestrationSamples.SequentialAsync),
    ("concurrent", "Agents working at the same time", OrchestrationSamples.ConcurrentAsync),
    ("handoff", "A triage agent passes the customer on", OrchestrationSamples.HandoffAsync),
    ("group-chat", "Agents taking turns on one task", OrchestrationSamples.GroupChatAsync),
    ("magentic", "A manager agent plans and delegates", OrchestrationSamples.MagenticAsync),
    ("workflow", "Graph workflow with human approval and checkpoints (no model)", WorkflowSample.RunAsync),
];

var name = args is [var first, ..] ? first : "";
var chosen = samples.Where(s => name == "all" || s.Name == name).ToList();

if (chosen.Count == 0)
{
    Console.WriteLine("Usage: dotnet run --project samples/PizzaChat.Samples -- <name | all>\n");

    foreach (var sample in samples)
    {
        Console.WriteLine($"  {sample.Name,-18} {sample.Description}");
    }

    return 1;
}

foreach (var sample in chosen)
{
    Console.WriteLine($"\n=== {sample.Name}: {sample.Description}");
    await sample.Run(settings);
}

return 0;
