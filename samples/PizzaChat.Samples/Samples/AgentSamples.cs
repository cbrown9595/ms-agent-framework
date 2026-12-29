using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PizzaChat.Agent;

namespace PizzaChat.Samples;

internal static class AgentSamples
{
    internal sealed record OrderDraft(string? CustomerName, string? Phone, IReadOnlyList<DraftLine> Lines);

    internal sealed record DraftLine(string Item, string? Size, int Quantity);

    public static async Task StructuredOutputAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);
        var agent = model.AsAIAgent(instructions: "Extract the pizza order from the customer's message.");

        var response = await agent.RunAsync<OrderDraft>(
            "Hi, it's Dana, 555-010-7777. Two large veg pizzas and a breadstick please.");

        var draft = response.Result;
        Console.WriteLine($"Name: {draft.CustomerName}, phone: {draft.Phone}");

        foreach (var line in draft.Lines)
        {
            Console.WriteLine($"  {line.Quantity} x {line.Size} {line.Item}");
        }
    }

    public static async Task AgentAsToolAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);

        var allergyExpert = model.AsAIAgent(
            instructions: "You know the kitchen. Cheese pizza contains milk and wheat. Chicken wings contain "
                + "neither. Answer in one sentence.",
            name: "AllergyExpert",
            description: "Answers questions about allergens in menu items.");

        var host = model.AsAIAgent(
            instructions: "You greet customers. Ask the AllergyExpert about ingredients; never guess.",
            tools: [allergyExpert.AsAIFunction()]);

        Console.WriteLine(await host.RunAsync("I can't have dairy. Is the cheese pizza OK for me?"));
    }

    public static async Task SkillsAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);

        // Only the skill's name and description are in the prompt until the model asks for the rest.
        var catering = new AgentInlineSkill(
            name: "party-orders",
            description: "How many pizzas to suggest for a party.",
            instructions: "Suggest one large pizza for every three people, rounded up. Use the price resource.")
            .AddResource("price", "A large cheese pizza costs $16.", "Price of a large pizza");

        var agent = model.AsAIAgent(new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = "You help customers plan orders. Be brief." },
            AIContextProviders = [new AgentSkillsProvider(catering)],
        });

        // Loading a skill needs the user's approval by default, so approve and continue.
        var session = await agent.CreateSessionAsync();
        var response = await agent.RunAsync("How much pizza for 10 people, and what will it cost?", session);

        while (response.Messages.SelectMany(m => m.Contents).OfType<ToolApprovalRequestContent>().ToList()
            is { Count: > 0 } requests)
        {
            var answers = new ChatMessage(ChatRole.User, [.. requests.Select(r => r.CreateResponse(true))]);
            response = await agent.RunAsync(answers, session);
        }

        Console.WriteLine(response);
    }
}
