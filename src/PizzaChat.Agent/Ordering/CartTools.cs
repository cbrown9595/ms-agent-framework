using System.ComponentModel;
using PizzaChat.Domain;

namespace PizzaChat.Agent.Ordering;

/// <summary>
/// Tools that change one conversation's order. Arguments come from the model and are treated as
/// untrusted input: the domain rules decide, and prices always come from the database.
/// A refused call returns a sentence telling the model what to do instead.
/// </summary>
internal sealed class CartTools(IOrderService orders, OrderingState state)
{
    private const int MaxNoteLength = 100;

    [Description("Adds a menu item to the current order.")]
    public async Task<string> AddItemAsync(
        [Description("Item name from the menu")] string item,
        [Description("How many")] int? quantity = 1,
        [Description("Required for pizzas. Leave empty if the customer did not say a size.")] PizzaSize? size = null,
        [Description("Sauce or instruction for this item")] string? note = null,
        CancellationToken cancellationToken = default)
    {
        var menu = await orders.GetMenuAsync(cancellationToken);

        if (menu.FindName(item) is not { } name)
        {
            return NotOnMenu(menu, item);
        }

        if (menu.HasSizes(name) && size is null)
        {
            return $"{ToolReplies.Refused}Ask which size of {name} they want: small, medium or large.";
        }

        var lineSize = menu.HasSizes(name) ? size : null;
        var line = new CartLine(name, lineSize, quantity ?? 1, menu.PriceOf(name, lineSize), Shorten(note));

        return state.Cart.TryAdd(line)
            ? $"Added. {CurrentOrder()}"
            : $"{ToolReplies.Refused}Quantity must be between 1 and {Cart.MaxQuantity} for each item.";
    }

    [Description("Removes a menu item from the current order.")]
    public async Task<string> RemoveItemAsync(
        [Description("Item name from the menu")] string item,
        [Description("How many to remove. Leave empty to remove all.")] int? quantity = null,
        [Description("Pizza size, if the order has more than one size")] PizzaSize? size = null,
        CancellationToken cancellationToken = default)
    {
        var menu = await orders.GetMenuAsync(cancellationToken);

        if (menu.FindName(item) is not { } name)
        {
            return NotOnMenu(menu, item);
        }

        return state.Cart.Remove(name, menu.HasSizes(name) ? size : null, quantity)
            ? CurrentOrder()
            : $"{ToolReplies.Refused}Nothing removed. {CurrentOrder()}";
    }

    [Description("Changes the sauce or instruction of an item already in the order. Do not add the item again for this.")]
    public async Task<string> SetNoteAsync(
        [Description("Item name from the menu")] string item,
        [Description("Sauce or instruction. Leave empty to take it off.")] string? note = null,
        [Description("Pizza size, if the order has more than one size")] PizzaSize? size = null,
        CancellationToken cancellationToken = default)
    {
        var menu = await orders.GetMenuAsync(cancellationToken);

        if (menu.FindName(item) is not { } name)
        {
            return NotOnMenu(menu, item);
        }

        return state.Cart.ChangeNote(name, menu.HasSizes(name) ? size : null, Shorten(note))
            ? $"Changed. {CurrentOrder()}"
            : $"{ToolReplies.Refused}That item is not in the order. {CurrentOrder()}";
    }

    [Description("Empties the order being built, when the customer cancels it.")]
    public string ClearOrder()
    {
        state.Cart.Clear();
        return "The current order is now empty. Orders already placed are not affected.";
    }

    [Description("Places the current order for pickup. Call once the customer has given their name and phone "
        + "number and has nothing more to add.")]
    public async Task<string> PlaceOrderAsync(
        [Description("Customer's name")] string customerName,
        [Description("Customer's 10 digit phone number")] string phoneNumber,
        [Description("Only if the customer already said whether they want a text")] bool? wantsTextAlert = null,
        CancellationToken cancellationToken = default)
    {
        if (state.Cart.IsEmpty && state.PlacedOrderId is { } placed)
        {
            return $"Order #{placed} is already placed. Do not place it again.";
        }

        if (OrderRules.Validate(customerName, phoneNumber, state.Cart) is { } problem)
        {
            return $"Not placed. {problem}";
        }

        var order = await orders.PlaceAsync(
            new OrderRequest(
                customerName, phoneNumber, [.. state.Cart.Lines], wantsTextAlert ?? false, state.ConfirmationKey),
            cancellationToken);

        state.Cart.Clear();
        state.PlacedOrderId = order.Id;
        state.ConfirmationKey = null;

        var next = wantsTextAlert is null
            ? "Ask whether they want a text alert when it is ready."
            : "Their text alert choice is saved. Thank them.";

        return $"Placed order #{order.Id}. Total {Money.Format(order.Total)}. "
            + $"Ready for pickup in {order.ReadyInMinutes} minutes. {next}";
    }

    [Description("Saves whether the customer wants a text message when the order just placed is ready.")]
    public async Task<string> SetTextAlertAsync(
        [Description("true for yes, false for no")] bool? wantsTextAlert = null,
        CancellationToken cancellationToken = default)
    {
        if (state.PlacedOrderId is not { } orderId)
        {
            return "No order is placed yet. Give their text choice to place_order instead.";
        }

        if (wantsTextAlert is not { } wanted)
        {
            return "Nothing changed. Call again with true or false.";
        }

        if (!await orders.SetTextAlertAsync(orderId, wanted, cancellationToken))
        {
            return $"Order #{orderId} was not found.";
        }

        var saved = wanted ? "They will get a text." : "No text will be sent.";
        return $"Saved for order #{orderId}. {saved} The question is answered: do not ask it again. "
            + "Thank them and say goodbye.";
    }

    private static string NotOnMenu(Menu menu, string item) =>
        $"{ToolReplies.Refused}'{item}' is not on the menu. The menu items are: {string.Join(", ", menu.Names)}. "
        + "Put a pizza's size in the size argument, not in the name.";

    private static string? Shorten(string? note)
    {
        var trimmed = note?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed[..Math.Min(trimmed.Length, MaxNoteLength)];
    }

    // Says plainly that nothing is placed: small models otherwise report an added item as a finished order.
    private string CurrentOrder() => state.Cart.IsEmpty
        ? "The current order is empty."
        : $"NOT placed yet. Items so far: {string.Join(", ", state.Cart.Lines.Select(l => l.Describe()))}. "
            + $"Subtotal {Money.Format(state.Cart.Total)}.";
}
