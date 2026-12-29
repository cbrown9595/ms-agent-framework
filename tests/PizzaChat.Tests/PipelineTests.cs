using Microsoft.Extensions.AI;
using PizzaChat.Agent.Ordering;

namespace PizzaChat.Tests;

/// <summary>Caching, compaction, middleware and lookups.</summary>
public sealed class PipelineTests
{
    [Fact]
    public async Task A_cached_model_response_still_reads_the_database()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.GetMenu)
            .Say("Cheese starts at $10.")
            // The second customer's first request is identical, so the tool call comes from the cache.
            // The menu has changed by then, so the next request differs and reaches the model again.
            .Say("Cheese starts at $11.");

        await shop.SendAsync("menu?", "first");
        await using (var db = shop.OpenDatabase())
        {
            db.MenuItems.First(i => i.Name == "Cheese Pizza").Price = 11;
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var second = await shop.SendAsync("menu?", "second");

        Assert.Equal("Cheese starts at $11.", second.Reply);
        Assert.Equal(3, shop.Model.Requests.Count);
        Assert.Contains("small $11", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_identical_request_is_answered_from_the_cache()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.Say("We are open 11 to 10.");

        await shop.SendAsync("hours?", "first");
        var second = await shop.SendAsync("hours?", "second");

        Assert.Equal("We are open 11 to 10.", second.Reply);
        Assert.Single(shop.Model.Requests);
    }

    [Fact]
    public async Task The_model_gets_the_same_instructions_and_tools_on_every_call()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"))
            .Say("Anything else?")
            .Say("Okay.");

        await shop.SendAsync("a breadstick");
        await shop.SendAsync("that is all");

        var prefixes = shop.Model.Options
            .Select(o => o!.Instructions + "|" + string.Join(",", o.Tools!.Select(t => t.Name)))
            .Distinct();

        Assert.Contains("place_order", Assert.Single(prefixes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_message_is_kept_in_the_history()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"))
            .Say("Anything else?")
            .Say("Okay.");

        await shop.SendAsync("a breadstick please");
        await shop.SendAsync("that is all");

        Assert.Contains(shop.Model.Requests[^1], m => m.Text == "a breadstick please");
    }

    [Fact]
    public async Task A_long_conversation_is_compacted_before_it_reaches_the_model()
    {
        await using var shop = await TestShop.CreateAsync(("CompactionTokenThreshold", "500"));
        var filler = new string('x', 600);

        for (var i = 0; i < 8; i++)
        {
            shop.Model.Say($"reply {i} {filler}");
            await shop.SendAsync($"message {i} {filler}");
        }

        var last = shop.Model.Requests[^1];
        Assert.DoesNotContain(last, m => m.Text.StartsWith("message 0", StringComparison.Ordinal));
        Assert.Contains(last, m => m.Text.StartsWith("message 7", StringComparison.Ordinal));

        // The stored history is complete; only what is sent to the model is shortened.
        var restored = await shop.Conversation.LoadAsync("test", TestContext.Current.CancellationToken);
        Assert.Equal(16, restored.Messages.Count);
    }

    [Fact]
    public async Task An_oversized_message_never_reaches_the_model()
    {
        await using var shop = await TestShop.CreateAsync(("MaxMessageLength", "20"));

        var turn = await shop.SendAsync(new string('a', 21));

        Assert.Contains("too long", turn.Reply, StringComparison.Ordinal);
        Assert.Empty(shop.Model.Requests);
    }

    [Fact]
    public async Task A_model_that_loops_on_tools_is_cut_off()
    {
        await using var shop = await TestShop.CreateAsync(("MaxToolIterations", "3"), ("CacheResponses", "false"));
        for (var i = 0; i < 10; i++)
        {
            shop.Model.Call(ToolNames.GetShopInfo);
        }

        await shop.SendAsync("hello");

        Assert.InRange(shop.Model.Requests.Count, 3, 4);
    }

    [Fact]
    public async Task A_repeated_identical_tool_call_is_not_run_again()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 2))
            .Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 2))
            .Say("Anything else?")
            .Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 2))
            .Say("Now four.");

        await shop.SendAsync("2 breadsticks");
        Assert.Contains("You already did this", shop.ToolResults(), StringComparison.Ordinal);

        // A new message from the customer may ask for the same thing again.
        await shop.SendAsync("2 more");
        Assert.Contains("4 x Breadsticks", shop.ToolResults(), StringComparison.Ordinal);
        Assert.DoesNotContain("6 x Breadsticks", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("customerName", "Maria Lopez", false)]
    [InlineData("phoneNumber", "555-010-0101", true)]
    [InlineData("customerName", "5550100101", true)]
    public async Task A_lookup_by_name_shows_less_than_a_lookup_by_phone(string argument, string value, bool details)
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.Call(ToolNames.FindOrders, (argument, value)).Say("Ready.");

        await shop.SendAsync("status?");

        var result = shop.ToolResults();
        Assert.Contains("ready for pickup", result, StringComparison.Ordinal);
        Assert.Equal(details, result.Contains("Total", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_the_model_says_after_a_tool_call_replaces_what_it_said_before()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.SayAndCall("What size?", ToolNames.AddItem, ("item", "bread sticks")).Say("Added. What size?");

        var turn = await shop.SendAsync("a breadstick and a veg pizza");

        Assert.Equal("Added. What size?", turn.Reply);
        Assert.Contains("1 x Breadsticks", shop.ToolResults(), StringComparison.Ordinal);

        // A reload shows the same.
        var restored = await shop.Conversation.LoadAsync("test", TestContext.Current.CancellationToken);
        Assert.Equal(["a breadstick and a veg pizza", "Added. What size?"], restored.Messages.Select(m => m.Text));
    }

    [Fact]
    public async Task What_the_model_said_before_a_tool_call_stays_if_nothing_follows()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.SayAndCall("We do not deliver.", ToolNames.GetShopInfo).Say(string.Empty);

        var turn = await shop.SendAsync("do you deliver?");

        Assert.Equal("We do not deliver.", turn.Reply);
        var restored = await shop.Conversation.LoadAsync("test", TestContext.Current.CancellationToken);
        Assert.Equal("We do not deliver.", restored.Messages[^1].Text);
    }

    [Fact]
    public async Task The_model_is_told_what_the_shop_sells()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.Say("We do not have that.");

        await shop.SendAsync("a pepperoni pizza");

        var instructions = Assert.Single(shop.Model.Options)!.Instructions!;
        Assert.Contains("Veg Pizza (small, medium or large)", instructions, StringComparison.Ordinal);
        Assert.Contains("Chicken Wings", instructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_order_in_progress_says_how_long_is_left()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.Call(ToolNames.FindOrders, ("phoneNumber", "555-010-0102")).Say("Nearly there.");

        await shop.SendAsync("status of 555-010-0102?");

        // The seeded order was placed 10 minutes ago and takes 30.
        Assert.Contains("ready in about 20 minutes", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tool_call_is_reported_to_the_user_interface()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.Call(ToolNames.GetShopInfo).Say("We do not deliver.");

        var turn = await shop.SendAsync("do you deliver?");

        Assert.Contains(turn.Events, e => e is Agent.Conversation.ChatEvent.ToolCalled { Name: ToolNames.GetShopInfo });
        Assert.Contains("Pickup only", shop.ToolResults(), StringComparison.Ordinal);
    }
}
