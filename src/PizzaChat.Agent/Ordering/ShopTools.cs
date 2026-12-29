using System.ComponentModel;
using PizzaChat.Domain;

namespace PizzaChat.Agent.Ordering;

/// <summary>Read-only tools that need no conversation state.</summary>
internal sealed class ShopTools(IOrderService orders, TimeProvider clock)
{
    [Description("Gets the menu with prices.")]
    public async Task<string> GetMenuAsync(CancellationToken cancellationToken = default)
    {
        var menu = await orders.GetMenuAsync(cancellationToken);

        var lines = menu.Items.GroupBy(i => i.Name).Select(group =>
        {
            var prices = group.Select(i => i.Size is { } size
                ? $"{size.ToString().ToLowerInvariant()} {Money.Format(i.Price)}"
                : $"{Money.Format(i.Price)} each");

            return $"{group.Key}: {string.Join(", ", prices)}";
        });

        return string.Join("\n", lines);
    }

    [Description("Use only when the customer asks about delivery, pickup, opening hours, payment or sauces.")]
    public async Task<string> GetShopInfoAsync(CancellationToken cancellationToken = default)
    {
        var facts = await orders.GetShopFactsAsync(cancellationToken);
        // Said here, next to the facts, because the model otherwise recites all of them.
        return "Give the customer only the fact they asked about.\n"
            + string.Join("\n", facts.Select(f => $"{f.Topic}: {f.Detail}"));
    }

    [Description("Use only when the customer asks about the status of an order they placed earlier. "
        + "Never use it while taking a new order. A name or a phone number is enough.")]
    public async Task<string> FindOrdersAsync(
        [Description("Name on the order. Not needed with a phone number.")] string? customerName = null,
        [Description("Phone number on the order. Not needed with a name.")] string? phoneNumber = null,
        CancellationToken cancellationToken = default)
    {
        // Small models sometimes pass a phone number as the name.
        if ((PhoneNumber.Normalize(phoneNumber) ?? PhoneNumber.Normalize(customerName)) is { } phone)
        {
            var byPhone = await orders.FindByPhoneAsync(phone, cancellationToken);
            return Describe(byPhone, includeDetails: true);
        }

        if (customerName?.Trim() is { Length: > 1 } name)
        {
            // Anyone can guess a name, so a name alone shows only the order number and status.
            var byName = await orders.FindByNameAsync(name, cancellationToken);
            return Describe(byName, includeDetails: false);
        }

        return "Nothing searched. Ask the customer for the name or phone number on the order.";
    }

    private string Describe(IReadOnlyList<Order> matches, bool includeDetails)
    {
        if (matches.Count == 0)
        {
            return "No order was found. Ask the customer to check the name or phone number.";
        }

        var lines = matches.Select(order =>
        {
            var status = order.Status switch
            {
                OrderStatus.InProgress => $"in progress, {TimeLeft(order)}",
                OrderStatus.ReadyForPickup => "ready for pickup",
                OrderStatus.PickedUp => "picked up",
                _ => throw new InvalidOperationException($"Unknown status {order.Status}."),
            };

            if (!includeDetails)
            {
                return $"Order #{order.Id}: {status}.";
            }

            var items = string.Join(", ", order.Lines.Select(l =>
                new CartLine(l.ItemName, l.Size, l.Quantity, l.UnitPrice, l.Note).Describe()));

            return $"Order #{order.Id}: {status}. Items: {items}. Total {Money.Format(order.Total)}.";
        });

        return string.Join("\n", lines);
    }

    private string TimeLeft(Order order)
    {
        var minutes = order.ReadyInMinutes - (int)(clock.GetUtcNow().UtcDateTime - order.CreatedUtc).TotalMinutes;
        return minutes > 0 ? $"ready in about {minutes} minutes" : "due now";
    }
}
