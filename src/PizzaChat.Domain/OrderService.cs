using Microsoft.EntityFrameworkCore;

namespace PizzaChat.Domain;

public interface IOrderService
{
    Task<Menu> GetMenuAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ShopFact>> GetShopFactsAsync(CancellationToken cancellationToken = default);

    Task<Order> PlaceAsync(
        OrderRequest request, CancellationToken cancellationToken = default);

    /// <summary>The order saved for an approved confirmation, or null if none was.</summary>
    Task<Order?> FindByConfirmationAsync(Guid confirmationKey, CancellationToken cancellationToken = default);

    /// <summary>Returns false if there is no such order.</summary>
    Task<bool> SetTextAlertAsync(int orderId, bool wantsTextAlert, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Order>> FindByPhoneAsync(string phone, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Order>> FindByNameAsync(string name, CancellationToken cancellationToken = default);
}

public sealed record OrderRequest(
    string CustomerName,
    string Phone,
    IReadOnlyList<CartLine> Lines,
    bool WantsTextAlert,
    Guid? ConfirmationKey = null);

/// <summary>The rules every order must pass, whoever asks for it.</summary>
public static class OrderRules
{
    public const int MaxNameLength = 60;

    /// <summary>Returns why the order cannot be placed, or null if it can.</summary>
    public static string? Validate(string? customerName, string? phoneNumber, Cart cart)
    {
        ArgumentNullException.ThrowIfNull(cart);

        if (cart.IsEmpty)
        {
            return "The order has no items. Ask the customer what they would like.";
        }

        var name = customerName?.Trim() ?? string.Empty;

        // A name without a letter is usually a phone number given in the wrong place.
        if (name.Length > MaxNameLength || !name.Any(char.IsLetter))
        {
            return "A customer name is needed. Ask for the name for the order.";
        }

        return PhoneNumber.Normalize(phoneNumber) is null
            ? "A 10 digit phone number is needed. Ask the customer for it."
            : null;
    }

    /// <summary>
    /// A model can fill in a plausible name or number that nobody gave, so both must appear in something
    /// the customer typed. Returns why they are not accepted, or null if they are.
    /// </summary>
    public static string? CheckGivenByCustomer(
        string name, string tenDigits, IReadOnlyCollection<string> customerMessages)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(tenDigits);
        ArgumentNullException.ThrowIfNull(customerMessages);

        if (!customerMessages.Any(m => string.Concat(m.Where(char.IsAsciiDigit)).Contains(tenDigits, StringComparison.Ordinal)))
        {
            return "The customer has not given that phone number. Ask them for it.";
        }

        var typed = customerMessages.SelectMany(Words).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return Words(name).All(typed.Contains)
            ? null
            : "The customer has not given that name. Ask them for it.";
    }

    private static string[] Words(string text) =>
        new string(text.Select(c => char.IsLetter(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Twenty minutes, plus five for each pizza, capped at an hour.</summary>
    public static int EstimateMinutes(IReadOnlyList<CartLine> lines)
    {
        var pizzas = lines.Where(l => l.Size is not null).Sum(l => l.Quantity);
        return Math.Min(20 + (5 * pizzas), 60);
    }
}

public sealed class OrderService(IDbContextFactory<PizzaDbContext> dbFactory, TimeProvider clock) : IOrderService
{
    private const int MaxLookupResults = 3;

    public async Task<Menu> GetMenuAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var items = await db.MenuItems.AsNoTracking().OrderBy(i => i.Id).ToListAsync(cancellationToken);
        return new Menu(items);
    }

    public async Task<IReadOnlyList<ShopFact>> GetShopFactsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ShopFacts.AsNoTracking().OrderBy(f => f.Id).ToListAsync(cancellationToken);
    }

    public async Task<Order> PlaceAsync(OrderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var cart = new Cart { Lines = [.. request.Lines] };

        if (OrderRules.Validate(request.CustomerName, request.Phone, cart) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        var order = new Order
        {
            CustomerName = request.CustomerName.Trim(),
            Phone = PhoneNumber.Normalize(request.Phone)!,
            Status = OrderStatus.InProgress,
            WantsTextAlert = request.WantsTextAlert,
            ReadyInMinutes = OrderRules.EstimateMinutes(request.Lines),
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
            ConfirmationKey = request.ConfirmationKey,
            Lines = request.Lines.Select(l => new OrderLine
            {
                ItemName = l.ItemName,
                Size = l.Size,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                Note = l.Note,
            }).ToList(),
        };

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);
        return order;
    }

    public async Task<Order?> FindByConfirmationAsync(
        Guid confirmationKey, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Orders.AsNoTracking()
            .SingleOrDefaultAsync(o => o.ConfirmationKey == confirmationKey, cancellationToken);
    }

    public async Task<bool> SetTextAlertAsync(
        int orderId, bool wantsTextAlert, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var changed = await db.Orders
            .Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.WantsTextAlert, wantsTextAlert), cancellationToken);
        return changed > 0;
    }

    public Task<IReadOnlyList<Order>> FindByPhoneAsync(string phone, CancellationToken cancellationToken = default) =>
        FindAsync(orders => orders.Where(o => o.Phone == phone), cancellationToken);

    public Task<IReadOnlyList<Order>> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);

        // Matches the full name or the first name, ignoring case. SQLite's lower() covers ASCII only.
#pragma warning disable CA1304, CA1311, CA1862 // These calls are translated to SQL, not run in .NET.
        var fullName = name.Trim().ToLowerInvariant();
        var firstName = fullName + " ";

        return FindAsync(
            orders => orders.Where(o =>
                o.CustomerName.ToLower() == fullName || o.CustomerName.ToLower().StartsWith(firstName)),
            cancellationToken);
#pragma warning restore CA1304, CA1311, CA1862
    }

    private async Task<IReadOnlyList<Order>> FindAsync(
        Func<IQueryable<Order>, IQueryable<Order>> filter, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await filter(db.Orders.AsNoTracking().Include(o => o.Lines))
            .OrderByDescending(o => o.CreatedUtc)
            .Take(MaxLookupResults)
            .ToListAsync(cancellationToken);
    }
}
