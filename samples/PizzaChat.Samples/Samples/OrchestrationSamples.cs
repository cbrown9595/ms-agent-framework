using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using PizzaChat.Agent;

namespace PizzaChat.Samples;

/// <summary>The five multi-agent patterns built into Agent Framework.</summary>
internal static class OrchestrationSamples
{
    public static async Task SequentialAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);
        var writer = Agent(model, "Writer", "Write a one-sentence menu description of the pizza named.");
        var editor = Agent(model, "Editor", "Shorten the previous description to under 12 words.");

        await RunAsync(AgentWorkflowBuilder.BuildSequential(writer, editor), "Veg pizza");
    }

    public static async Task ConcurrentAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);
        var taste = Agent(model, "Chef", "You are a chef. Judge the idea for taste in one sentence.");
        var cost = Agent(model, "Manager", "You watch costs. Judge the idea for cost in one sentence.");

        await RunAsync(
            AgentWorkflowBuilder.BuildConcurrent([taste, cost]), "A pizza topped with truffle.", sideBySide: true);
    }

    public static async Task HandoffAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);
        var triage = Agent(model, "Triage", "Hand every question to the right colleague. Do not answer it yourself.");
        var hours = Agent(model, "Hours", "You know the shop opens 11 am to 10 pm daily. Answer in one sentence.");
        var complaints = Agent(model, "Complaints", "Apologize and offer to remake the order. One sentence.");

        var workflow = AgentWorkflowBuilder.CreateHandoffBuilderWith(triage)
            .WithHandoffs(triage, [hours, complaints])
            .Build();

        await RunAsync(workflow, "My pizza arrived cold last night.");
    }

    public static async Task GroupChatAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);
        var inventor = Agent(model, "Inventor", "Propose or improve a name for a new pizza. One sentence.");
        var critic = Agent(model, "Critic", "Point out one weakness of the latest name. One sentence.");

        var workflow = AgentWorkflowBuilder
            .CreateGroupChatBuilderWith(agents => new RoundRobinGroupChatManager(agents) { MaximumIterationCount = 3 })
            .AddParticipants([inventor, critic])
            .Build();

        await RunAsync(workflow, "Name a spicy chicken pizza.");
    }

    public static async Task MagenticAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);
        // Each role is told what is out of scope: otherwise the team keeps adding fees and prep time, and the
        // manager never finds the request answered.
        var manager = Agent(model, "Manager", "You coordinate the team. Once Pricing has given the cost and Kitchen "
            + "the time, the request is answered: give the final answer in two sentences.");
        var prices = Agent(model, "Pricing", "A large pizza costs $16 and feeds three. There are no other charges. "
            + "Answer in one sentence with numbers.");
        var kitchen = Agent(model, "Kitchen", "The kitchen bakes four pizzas every 15 minutes, and that is the whole "
            + "wait. Answer in one sentence with the time.");

        // Limits stop a team that goes in circles. Resets must be above 0: at 0 this version stops after planning.
        var workflow = AgentWorkflowBuilder.CreateMagenticBuilderWith(manager)
            .AddParticipants([prices, kitchen])
            .RequirePlanSignoff(false)
            .WithMaxRounds(10)
            .WithMaxStalls(3)
            .WithMaxResets(2)
            .Build();

        await RunAsync(workflow, "What do pizzas for 12 people cost, and how long will they take?", showResult: true);
    }

    private static ChatClientAgent Agent(IChatClient model, string name, string instructions) =>
        model.AsAIAgent(instructions: instructions, name: name, description: instructions);

    /// <param name="sideBySide">Agents answer at once, so each reply is held until it is complete.</param>
    private static async Task RunAsync(
        Workflow workflow, string request, bool showResult = false, bool sideBySide = false)
    {
        var held = new Dictionary<string, StringBuilder>();
        Console.WriteLine($"Request: {request}");

        await using var run = await InProcessExecution.RunStreamingAsync(
            workflow, new List<ChatMessage> { new(ChatRole.User, request) });
        await run.TrySendMessageAsync(new TurnToken(emitEvents: true));

        string? speaker = null;

        await foreach (var workflowEvent in run.WatchStreamAsync())
        {
            switch (workflowEvent)
            {
                case AgentResponseUpdateEvent { Update.Text.Length: > 0 } update when sideBySide:
                    var author = update.Update.AuthorName ?? update.ExecutorId;

                    if (!held.TryGetValue(author, out var reply))
                    {
                        held[author] = reply = new StringBuilder();
                    }

                    reply.Append(update.Update.Text);
                    break;
                case AgentResponseUpdateEvent { Update.Text.Length: > 0 } update:
                    if (update.ExecutorId != speaker)
                    {
                        speaker = update.ExecutorId;
                        Console.Write($"\n[{update.Update.AuthorName ?? speaker}] ");
                    }

                    Console.Write(update.Update.Text);
                    break;
                // The manager's closing answer is not streamed; it arrives as the workflow's output.
                case WorkflowOutputEvent { Data: IEnumerable<ChatMessage> messages } when showResult:
                    Console.Write($"\n[Result] {messages.LastOrDefault()?.Text}");
                    break;
                case WorkflowErrorEvent error:
                    Console.WriteLine($"\nWorkflow error: {error.Exception?.Message}");
                    break;
                case ExecutorFailedEvent failed:
                    Console.WriteLine($"\n{failed.ExecutorId} failed: {failed.Data?.Message}");
                    break;
            }
        }

        foreach (var (author, reply) in held)
        {
            Console.Write($"\n[{author}] {reply}");
        }

        Console.WriteLine();
    }
}
