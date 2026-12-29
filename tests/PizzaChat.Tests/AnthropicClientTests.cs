using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using PizzaChat.Agent;
using PizzaChat.Agent.Ordering;

namespace PizzaChat.Tests;

/// <summary>
/// The whole order flow through the real Claude client against a stand-in API, to check what the app
/// puts on the wire. No key and no network are needed.
/// </summary>
public sealed class AnthropicClientTests
{
    [Fact]
    public async Task An_order_is_placed_through_the_Claude_client_with_valid_requests()
    {
        var api = new FakeClaudeApi();
        api.Call(ToolNames.AddItem, """{"item":"Cheese Pizza","size":"Medium","quantity":1}""")
            .Say("Anything else?")
            .Call(ToolNames.PlaceOrder, """{"customerName":"John Doe","phoneNumber":"555-123-4567"}""")
            .Say("Done. Would you like a text alert?");

        await using var shop = await CreateShopAsync(api, new AgentOptions { Think = false });

        await shop.SendAsync("a medium cheese pizza");
        var summary = await shop.SendAsync("no. John Doe 555-123-4567");
        var placed = await shop.SendAsync("yes");

        Assert.NotNull(summary.Confirmation);
        Assert.NotNull(placed.Placed);
        Assert.Equal("Done. Would you like a text alert?", placed.Reply);
        Assert.Single(await shop.NewOrdersAsync());

        Assert.Equal(4, api.Requests.Count);
        Assert.All(api.Requests, request =>
        {
            Assert.Equal("claude-haiku-5-5", (string?)request["model"]);
            Assert.Equal(4096, (int?)request["max_tokens"]);
            Assert.Null(request["temperature"]);
            Assert.Null(request["top_p"]);
            Assert.Null(request["top_k"]);
            Assert.Equal("ephemeral", (string?)request["cache_control"]?["type"]);
            Assert.Equal("disabled", (string?)request["thinking"]?["type"]);
            Assert.Contains("Slice House", request["system"]!.ToJsonString());
            Assert.Contains(request["tools"]!.AsArray(), tool => (string?)tool!["name"] == ToolNames.PlaceOrder);

            // A trailing assistant message would be rejected.
            Assert.Equal("user", (string?)request["messages"]!.AsArray()[^1]!["role"]);
        });
    }

    [Fact]
    public async Task Thinking_is_left_to_the_model_when_Think_is_on()
    {
        var api = new FakeClaudeApi().Say("Hello.");
        await using var shop = await CreateShopAsync(api, new AgentOptions { Think = true });

        await shop.SendAsync("hi");

        Assert.NotEqual("disabled", (string?)Assert.Single(api.Requests)["thinking"]?["type"]);
    }

    // With thinking on, the API refuses a request whose earlier content differs from what it was before.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_change_at_confirmation_never_rewrites_what_was_already_sent(bool think)
    {
        var api = new FakeClaudeApi();
        api.Reply(
                api.Tool(ToolNames.AddItem, """{"item":"Cheese Pizza","size":"Large"}"""),
                api.Tool(ToolNames.PlaceOrder, """{"customerName":"Guess","phoneNumber":"000-000-0000"}"""))
            .Say("Name and phone number?")
            .Call(ToolNames.PlaceOrder, """{"customerName":"Lee","phoneNumber":"312-745-8862"}""")
            .Call(ToolNames.RemoveItem, """{"item":"Cheese Pizza"}""")
            .Call(ToolNames.AddItem, """{"item":"Cheese Pizza","size":"Medium"}""")
            .Call(ToolNames.PlaceOrder, """{"customerName":"Lee","phoneNumber":"312-745-8862"}""")
            .Say("Done.")
            .Say("You are welcome.");

        await using var shop = await CreateShopAsync(api, new AgentOptions { Think = think });

        await shop.SendAsync("one large cheese pizza, nothing else");
        await shop.SendAsync("Lee 312-745-8862");
        await shop.SendAsync("make it medium instead");
        var placed = await shop.SendAsync("yes");
        await shop.SendAsync("thanks");

        Assert.NotNull(placed.Placed);
        Assert.Equal(8, api.Requests.Count);
        Assert.Equal(think, Blocks(api.Requests[^1]).Any(b => b.Contains("signature-1", StringComparison.Ordinal)));

        for (var i = 1; i < api.Requests.Count; i++)
        {
            var before = Blocks(api.Requests[i - 1]);
            var after = Blocks(api.Requests[i]);
            Assert.True(
                after.Count >= before.Count && before.SequenceEqual(after.Take(before.Count)),
                $"Request {i + 1} rewrites earlier content.\nBefore:\n{string.Join("\n", before)}\n"
                    + $"After:\n{string.Join("\n", after)}");
        }
    }

    [Fact]
    public async Task Thinking_is_left_out_once_compaction_has_shortened_the_history()
    {
        var api = new FakeClaudeApi();
        await using var shop = await CreateShopAsync(api, new AgentOptions { Think = true }, ("CompactionTokenThreshold", "500"));
        var filler = new string('x', 600);

        for (var i = 0; i < 8; i++)
        {
            api.Say($"reply {i} {filler}");
            await shop.SendAsync($"message {i} {filler}");
        }

        var early = Blocks(api.Requests[1]);
        var late = Blocks(api.Requests[^1]);
        Assert.Contains(early, b => b.Contains("signature-1", StringComparison.Ordinal));
        Assert.DoesNotContain(late, b => b.Contains("message 0", StringComparison.Ordinal));
        Assert.DoesNotContain(late, b => b.Contains("signature", StringComparison.Ordinal));
    }

    /// <summary>A request's messages as a flat list of role and block, which is what the API compares.</summary>
    private static List<string> Blocks(JsonObject request) =>
    [
        .. request["messages"]!.AsArray().SelectMany(message =>
        {
            var content = message!["content"] is JsonArray blocks
                ? blocks.Select(b => b!.DeepClone().AsObject())
                : [new JsonObject { ["type"] = "text", ["text"] = (string?)message["content"] }];

            return content.Select(block =>
            {
                block.Remove("cache_control");
                return $"{(string?)message["role"]} {block.ToJsonString()}";
            });
        }),
    ];

    private static Task<TestShop> CreateShopAsync(
        FakeClaudeApi api, AgentOptions options, params (string Key, string Value)[] settings) =>
        TestShop.CreateAsync(
            AnthropicChatClient.Create(
                options,
                new AnthropicClient { ApiKey = "not-a-real-key", HttpClient = new HttpClient(api), MaxRetries = 0 }),
            settings);

    /// <summary>Records each request and streams back the next scripted reply.</summary>
    private sealed class FakeClaudeApi : HttpMessageHandler
    {
        private readonly Queue<Part[]> _replies = new();
        private int _calls;

        public List<JsonObject> Requests { get; } = [];

        public FakeClaudeApi Say(string text) => Reply(Text(text));

        public FakeClaudeApi Call(string tool, string arguments) => Reply(Tool(tool, arguments));

        /// <summary>One response with several blocks.</summary>
        public FakeClaudeApi Reply(params Part[] parts)
        {
            _replies.Enqueue(parts);
            return this;
        }

        public static Part Text(string text) => new(
            new JsonObject { ["type"] = "text", ["text"] = "" },
            new JsonObject { ["type"] = "text_delta", ["text"] = text });

        public Part Tool(string tool, string arguments) => new(
            new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = $"toolu_{++_calls}",
                ["name"] = tool,
                ["input"] = new JsonObject(),
            },
            new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = arguments });

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            Requests.Add(body);
            var parts = _replies.Dequeue().ToList();
            var stopReason = parts.Any(p => (string?)p.Block["type"] == "tool_use") ? "tool_use" : "end_turn";

            // As the real API may: with thinking on, a reply opens with a signed thinking block.
            if ((string?)body["thinking"]?["type"] != "disabled")
            {
                parts.Insert(0, new Part(
                    new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = "" },
                    new JsonObject { ["type"] = "signature_delta", ["signature"] = $"signature-{Requests.Count}" }));
            }

            var stream = new StringBuilder();
            Append(stream, "message_start", new JsonObject
            {
                ["message"] = new JsonObject
                {
                    ["id"] = $"msg_{Requests.Count}",
                    ["type"] = "message",
                    ["role"] = "assistant",
                    ["model"] = "claude-haiku-5-5",
                    ["content"] = new JsonArray(),
                    ["stop_reason"] = null,
                    ["stop_sequence"] = null,
                    ["usage"] = new JsonObject { ["input_tokens"] = 10, ["output_tokens"] = 1 },
                },
            });

            for (var index = 0; index < parts.Count; index++)
            {
                Append(stream, "content_block_start",
                    new JsonObject { ["index"] = index, ["content_block"] = parts[index].Block });
                Append(stream, "content_block_delta", new JsonObject { ["index"] = index, ["delta"] = parts[index].Delta });
                Append(stream, "content_block_stop", new JsonObject { ["index"] = index });
            }

            Append(stream, "message_delta", new JsonObject
            {
                ["delta"] = new JsonObject { ["stop_reason"] = stopReason, ["stop_sequence"] = null },
                ["usage"] = new JsonObject { ["output_tokens"] = 5 },
            });
            Append(stream, "message_stop", new JsonObject());

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(stream.ToString(), Encoding.UTF8, "text/event-stream"),
            };
        }

        private static void Append(StringBuilder stream, string type, JsonObject data)
        {
            data["type"] = type;
            stream.Append("event: ").Append(type).Append("\ndata: ").Append(data.ToJsonString(JsonSerializerOptions.Web)).Append("\n\n");
        }

        public sealed record Part(JsonObject Block, JsonObject Delta);
    }
}
