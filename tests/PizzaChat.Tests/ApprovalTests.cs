using System.Globalization;
using Microsoft.Extensions.AI;
using PizzaChat.Agent.Conversation;
using PizzaChat.Agent.Ordering;
using PizzaChat.Domain;

namespace PizzaChat.Tests;

/// <summary>The human-in-the-loop step: nothing is saved until the customer says yes.</summary>
public sealed class ApprovalTests
{
    private static readonly (string, object?)[] Customer = [("customerName", "John Doe"), ("phoneNumber", "555-123-4567")];

    private static async Task<TestShop> ShopAwaitingConfirmationAsync()
    {
        var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Cheese Pizza"), ("size", "Medium"))
            .Say("Anything else?")
            .Call(ToolNames.PlaceOrder, Customer);

        await shop.SendAsync("a medium cheese pizza");
        await shop.SendAsync("no. John Doe 555-123-4567");
        return shop;
    }

    [Fact]
    public async Task Place_order_shows_a_summary_from_the_database_and_saves_nothing()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "cheese pizza"), ("quantity", 1), ("size", "medium"))
            .Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 4))
            .Call(ToolNames.PlaceOrder, Customer);

        var turn = await shop.SendAsync("medium cheese pizza and 4 breadsticks, John Doe 555-123-4567");

        var summary = Assert.IsType<OrderSummary>(turn.Confirmation?.Summary);
        Assert.Equal(21m, summary.Total);
        Assert.Equal(25, summary.ReadyInMinutes);
        Assert.Equal("555-123-4567", summary.Phone);
        Assert.Equal(2, summary.Lines.Count);
        Assert.Empty(await shop.NewOrdersAsync());
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("Yes, please.")]
    [InlineData("  YES!  ")]
    public async Task A_confirmation_word_saves_the_order(string reply)
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Model.Say("Done. Would you like a text alert?");

        var turn = await shop.SendAsync(reply);

        var order = Assert.Single(await shop.NewOrdersAsync());
        Assert.Equal(("John Doe", "5551234567", 13m), (order.CustomerName, order.Phone, order.Total));
        Assert.Equal(order.Id, turn.Placed?.Receipt.OrderNumber);
        Assert.Equal("Done. Would you like a text alert?", turn.Reply);
    }

    [Theory]
    [InlineData("no")]
    [InlineData("yes but make it large")]
    [InlineData("yesterday's order was better")]
    public async Task Any_other_reply_saves_nothing_and_goes_to_the_model(string reply)
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Model.Say("Okay, what should I change?");

        var turn = await shop.SendAsync(reply);

        Assert.Empty(await shop.NewOrdersAsync());
        Assert.Equal("Okay, what should I change?", turn.Reply);
        Assert.Contains(shop.Model.Requests[^1], m => m.Role == ChatRole.User && m.Text == reply);
    }

    [Fact]
    public async Task A_changed_order_is_offered_again_with_the_new_total()
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Chicken Wings"), ("quantity", 6))
            .Call(ToolNames.PlaceOrder, Customer);

        var turn = await shop.SendAsync("add 6 wings");

        Assert.Equal(22m, turn.Confirmation?.Summary.Total);
        Assert.Empty(await shop.NewOrdersAsync());
    }

    [Fact]
    public async Task Items_added_in_the_same_reply_as_place_order_are_in_the_summary()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .CallMany(
                (ToolNames.AddItem, [("item", "Cheese Pizza"), ("size", "Large")]),
                (ToolNames.PlaceOrder,
                    [("customerName", "Steve Donald"), ("phoneNumber", "123-456-7890"), ("wantsTextAlert", false)]));

        var turn = await shop.SendAsync("one large cheese pizza. Steve Donald, 123-456-7890. no text");

        Assert.Equal(16m, turn.Confirmation?.Summary.Total);
        Assert.False(turn.Confirmation?.Summary.WantsTextAlert);
        Assert.Equal(1, turn.Confirmation?.Summary.Lines.Single().Quantity);
        Assert.Single(shop.Model.Requests);

        shop.Model.Say("Thank you!");
        await shop.SendAsync("yes");

        var order = Assert.Single(await shop.NewOrdersAsync());
        Assert.False(order.WantsTextAlert);
        Assert.Equal(1, Assert.Single(order.Lines).Quantity);
    }

    [Fact]
    public async Task An_item_added_beside_place_order_is_not_left_out_of_a_non_empty_order()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Cheese Pizza"), ("size", "Large"))
            .Say("Anything else?")
            .CallMany(
                (ToolNames.AddItem, [("item", "Breadsticks"), ("quantity", 2)]),
                (ToolNames.PlaceOrder, [.. Customer]));

        await shop.SendAsync("a large cheese pizza");
        var turn = await shop.SendAsync("and 2 breadsticks, John Doe 555-123-4567, that is all");

        Assert.Equal(20m, turn.Confirmation?.Summary.Total);
        Assert.DoesNotContain("has no items", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_order_is_not_offered_when_an_item_beside_it_was_refused()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .CallMany(
                (ToolNames.AddItem, [("item", "Breadsticks")]),
                (ToolNames.AddItem, [("item", "Veg Pizza")]),
                (ToolNames.PlaceOrder, [.. Customer]))
            .Say("Which size of veg pizza?");

        var turn = await shop.SendAsync("breadsticks and a veg pizza, John Doe 555-123-4567");

        Assert.Null(turn.Confirmation);
        Assert.Equal("Which size of veg pizza?", turn.Reply);
    }

    [Theory]
    [InlineData("", "555-123-4567")]
    [InlineData("John", "12345")]
    [InlineData("555-123-4567", "555-123-4567")]
    public async Task An_invalid_order_is_never_offered(string name, string phone)
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"))
            .Call(ToolNames.PlaceOrder, ("customerName", name), ("phoneNumber", phone))
            .Say("Could I have your name and phone number?");

        var turn = await shop.SendAsync("one breadstick");

        Assert.Null(turn.Confirmation);
        Assert.Empty(await shop.NewOrdersAsync());
        Assert.Equal(0, shop.Model.RemainingSteps);
    }

    [Theory]
    [InlineData("John Doe", "555-123-4567", "john doe")]
    [InlineData("John Doe", "415-867-2209", "415-867-2209")]
    public async Task A_name_or_phone_the_customer_never_typed_is_not_offered(string name, string phone, string typed)
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"))
            .Call(ToolNames.PlaceOrder, ("customerName", name), ("phoneNumber", phone))
            .Say("Could I have your details?");

        var turn = await shop.SendAsync($"one breadstick, {typed}");

        Assert.Null(turn.Confirmation);
        Assert.Contains(
            shop.Model.Requests[^1].SelectMany(m => m.Contents.OfType<FunctionResultContent>()),
            r => r.Result?.ToString()?.Contains("has not given", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task A_model_that_keeps_placing_an_invalid_order_is_stopped()
    {
        await using var shop = await TestShop.CreateAsync();
        for (var i = 0; i < 4; i++)
        {
            shop.Model.Call(ToolNames.PlaceOrder, Customer);
        }

        var turn = await shop.SendAsync("order");

        Assert.Null(turn.Confirmation);
        Assert.Equal(0, shop.Model.RemainingSteps);

        // The conversation still works afterwards.
        shop.Model.Say("What would you like?");
        Assert.Equal("What would you like?", (await shop.SendAsync("hello")).Reply);
    }

    [Fact]
    public async Task A_waiting_confirmation_survives_an_application_restart()
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Restart();

        var restored = await shop.Conversation.LoadAsync("test", TestContext.Current.CancellationToken);
        Assert.Equal(13m, restored.Messages[^1].Order?.Total);
        Assert.Contains(restored.Messages, m => m.FromCustomer && m.Text == "a medium cheese pizza");

        shop.Model.Say("Thanks!");
        await shop.SendAsync("yes");

        Assert.Single(await shop.NewOrdersAsync());
    }

    [Fact]
    public async Task A_model_failure_after_saving_does_not_place_the_order_twice()
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Model.Fail();

        await Assert.ThrowsAsync<HttpRequestException>(() => shop.SendAsync("yes"));
        Assert.Single(await shop.NewOrdersAsync());

        shop.Model.Say("Your order is placed.");
        var turn = await shop.SendAsync("yes");

        var order = Assert.Single(await shop.NewOrdersAsync());
        Assert.Equal("Your order is placed.", turn.Reply);

        // The failed reply must not cost the customer their order number.
        Assert.Equal(order.Id, turn.Placed?.Receipt.OrderNumber);
    }

    [Fact]
    public async Task A_reload_shows_the_confirmation_and_the_placed_order_where_they_were()
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Model.Say("Would you like a text alert?");
        await shop.SendAsync("yes");
        shop.Restart();

        var restored = await shop.Conversation.LoadAsync("test", TestContext.Current.CancellationToken);
        var order = Assert.Single(await shop.NewOrdersAsync());

        Assert.Equal(
            [
                "customer: a medium cheese pizza",
                "shop: Anything else?",
                "customer: no. John Doe 555-123-4567",
                "card: waiting",
                "customer: yes",
                $"card: {order.Id}",
                "shop: Would you like a text alert?",
            ],
            restored.Messages.Select(m => m.Order is { } card
                ? $"card: {card.OrderNumber?.ToString(CultureInfo.InvariantCulture) ?? "waiting"}"
                : $"{(m.FromCustomer ? "customer" : "shop")}: {m.Text}"));
    }

    [Fact]
    public async Task A_refused_order_is_not_reported_as_a_tool_that_was_used()
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Model
            .Call(ToolNames.RemoveItem, ("item", "Cheese Pizza"))
            .Say("Removed.");

        var turn = await shop.SendAsync("wait, remove the pizza");

        Assert.Equal([ToolNames.RemoveItem], ToolsUsed(turn));
    }

    [Fact]
    public async Task An_order_refused_for_bad_details_is_not_reported_as_a_tool_that_was_used()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"))
            .Call(ToolNames.PlaceOrder, ("customerName", "John"), ("phoneNumber", "12345"))
            .Say("Could I have your phone number?");

        var turn = await shop.SendAsync("one breadstick, John 12345");

        Assert.Equal([ToolNames.AddItem], ToolsUsed(turn));
    }

    [Fact]
    public async Task A_confirmed_order_is_reported_as_a_tool_that_was_used()
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Model.Say("Done.");

        var turn = await shop.SendAsync("yes");

        Assert.Equal([ToolNames.PlaceOrder], ToolsUsed(turn));
    }

    private static IEnumerable<string> ToolsUsed(Turn turn) =>
        turn.Events.OfType<ChatEvent.ToolCalled>().Select(e => e.Name);

    [Fact]
    public async Task Two_conversations_keep_separate_orders()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model
            .Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", 2))
            .Say("Anything else?")
            .Call(ToolNames.RemoveItem, ("item", "Breadsticks"))
            .Say("Your order is empty.");

        await shop.SendAsync("2 breadsticks", "first");
        await shop.SendAsync("remove the breadsticks", "second");

        Assert.Contains("The current order is empty.", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pizza_without_a_size_is_not_added()
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.Call(ToolNames.AddItem, ("item", "Veg Pizza")).Say("Which size?");

        await shop.SendAsync("a veg pizza");

        Assert.Contains("Ask which size", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(Cart.MaxQuantity + 1)]
    public async Task A_quantity_outside_the_limits_is_refused(int quantity)
    {
        await using var shop = await TestShop.CreateAsync();
        shop.Model.Call(ToolNames.AddItem, ("item", "Breadsticks"), ("quantity", quantity)).Say("Sorry.");

        await shop.SendAsync("breadsticks");

        Assert.Contains("Quantity must be between", shop.ToolResults(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_text_alert_answer_is_saved_on_the_order_just_placed()
    {
        await using var shop = await ShopAwaitingConfirmationAsync();
        shop.Model
            .Say("Would you like a text alert?")
            .Call(ToolNames.SetTextAlert, ("wantsTextAlert", true))
            .Say("Thank you!");

        await shop.SendAsync("yes");
        await shop.SendAsync("yes, please");

        Assert.True(Assert.Single(await shop.NewOrdersAsync()).WantsTextAlert);
    }
}
