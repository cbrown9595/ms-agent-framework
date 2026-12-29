using Microsoft.EntityFrameworkCore;
using PizzaChat.Agent.Ordering;

namespace PizzaChat.Tests;

/// <summary>What happens when something goes wrong part way: failures, stops, floods and old data.</summary>
public sealed class RecoveryTests
{
    private static readonly (string, object?)[] Customer = [("customerName", "John Doe"), ("phoneNumber", "555-123-4567")];

    private static async Task<TestShop> ShopAwaitingConfirmationAsync(params (string Key, string Value)[] settings)
    {
        var shop = await TestShop.CreateAsync(settings);
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 2))
            .Call(ToolNames.PlaceOrder, Customer);

        await shop.SendAsync("2 breadsticks, John Doe 555-123-4567");
        return shop;
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task A_message_sent_again_after_a_failure_does_not_add_its_items_twice(string cache)
    {
        await using var shop = await TestShop.CreateAsync(("CacheResponses", cache));
        shop.Model.Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 2)).Fail();
        await Assert.ThrowsAsync<HttpRequestException>(() => shop.SendAsync("2 breadsticks"));

        // With the cache on, the first request of the retry is answered from it with the same tool call.
        if (cache == "false")
        {
            shop.Model.Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 2));
        }

        shop.Model.Say("Anything else?");
        await shop.SendAsync("2 breadsticks");

        Assert.Contains("2 x Breadsticks", shop.ToolResults(), StringComparison.Ordinal);
        Assert.DoesNotContain("4 x Breadsticks", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_customer_is_told_when_there_is_no_reply()
    {
        await using var shop = await TestShop.CreateAsync();
        for (var i = 0; i < 4; i++)
        {
            shop.Model.Call(ToolNames.PlaceOrder, Customer);
        }

        var turn = await shop.SendAsync("order");

        Assert.StartsWith("Sorry", turn.Reply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_message_that_is_too_long_leaves_a_waiting_order_waiting()
    {
        await using var shop = await ShopAwaitingConfirmationAsync();

        var refused = await shop.SendAsync(new string('a', 1001));
        shop.Model.Say("Done.");
        var turn = await shop.SendAsync("yes");

        Assert.Contains("too long", refused.Reply, StringComparison.Ordinal);
        Assert.NotNull(turn.Placed);
        Assert.Single(await shop.NewOrdersAsync());
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("make it three")]
    public async Task An_order_saved_just_before_a_stop_is_not_placed_again(string next)
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        var cancellation = TestContext.Current.CancellationToken;
        var before = await shop.Sessions.LoadAsync("test", cancellation);
        shop.Model.Say("Done.");
        await shop.SendAsync("yes");

        // As if the application stopped after saving the order and before saving the conversation.
        await shop.Sessions.SaveAsync("test", before!, cancellation);
        shop.Restart();
        shop.Model.Say("Your order is already placed.");
        var turn = await shop.SendAsync(next);

        var order = Assert.Single(await shop.NewOrdersAsync());
        Assert.Equal(order.Id, turn.Placed?.Receipt.OrderNumber);
        Assert.Null(turn.Confirmation);
    }

    [Fact]
    public async Task A_sauce_can_be_added_to_an_item_already_in_the_order()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 4))
            .Say("Anything else?")
            .Call(ToolNames.SetNote, ("item", "bread sticks"), ("note", "marinara"))
            .Say("Marinara it is.");

        await shop.SendAsync("4 breadsticks");
        await shop.SendAsync("with marinara please");

        Assert.Contains("4 x Breadsticks (marinara). Subtotal $8", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MessagesPerMinute", "first")]
    [InlineData("TotalMessagesPerMinute", "second")]
    public async Task Too_many_messages_in_a_minute_do_not_reach_the_model(string limit, string nextChat)
    {
        await using var shop = await TestShop.CreateAsync((limit, "2"));
        shop.Model.Say("one").Say("two");
        await shop.SendAsync("hello", "first");
        await shop.SendAsync("hello again", "first");

        var turn = await shop.SendAsync("and again", nextChat);

        Assert.Contains("Too many messages", turn.Reply, StringComparison.Ordinal);
        Assert.Equal(2, shop.Model.Requests.Count);
    }

    [Fact]
    public async Task Only_old_chats_are_deleted()
    {
        await using var shop = await TestShop.CreateAsync();
        var cancellation = TestContext.Current.CancellationToken;
        await shop.Sessions.SaveAsync("old", "{}", cancellation);
        await shop.Sessions.SaveAsync("new", "{}", cancellation);
        await using (var db = shop.OpenDatabase())
        {
            await db.ChatSessions.Where(s => s.Id == "old").ExecuteUpdateAsync(
                s => s.SetProperty(c => c.UpdatedUtc, DateTime.UtcNow.AddDays(-31)), cancellation);
        }

        Assert.Equal(1, await shop.Sessions.DeleteOlderThanAsync(TimeSpan.FromDays(30), cancellation));

        Assert.Null(await shop.Sessions.LoadAsync("old", cancellation));
        Assert.NotNull(await shop.Sessions.LoadAsync("new", cancellation));
    }
}
