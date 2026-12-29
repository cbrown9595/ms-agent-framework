using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using PizzaChat.Agent;

namespace PizzaChat.Samples;

/// <summary>
/// Model Context Protocol, both ends. This program starts a copy of itself as a local MCP server
/// and gives the server's tools to an agent.
/// </summary>
internal static class McpSample
{
    public const string ServerArgument = "mcp-server";

    public static async Task RunServerAsync()
    {
        var options = new McpServerOptions
        {
            ToolCollection =
            [
                McpServerTool.Create(
                    () => "The oven queue is 12 minutes long.",
                    new() { Name = "get_oven_wait", Description = "How long the oven queue is right now." }),
            ],
        };

        await using var server = McpServer.Create(new StdioServerTransport("slice-house-kitchen"), options);
        await server.RunAsync();
    }

    public static async Task RunAsync(AgentOptions settings)
    {
        var program = typeof(McpSample).Assembly.Location;

        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new()
        {
            Name = "kitchen",
            Command = "dotnet",
            Arguments = [program, ServerArgument],
        }));

        var tools = await client.ListToolsAsync();
        Console.WriteLine($"Server offers: {string.Join(", ", tools.Select(t => t.Name))}");

        using var model = AnthropicChatClient.Create(settings);
        var agent = model.AsAIAgent(
            instructions: "You answer customers. Use your tools for kitchen facts.",
            tools: [.. tools.Cast<AITool>()]);

        Console.WriteLine(await agent.RunAsync("How long is the wait at the oven right now?"));
    }
}
