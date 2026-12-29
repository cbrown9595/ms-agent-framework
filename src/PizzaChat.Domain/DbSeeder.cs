using Microsoft.EntityFrameworkCore;

namespace PizzaChat.Domain;

public static class DbSeeder
{
    /// <summary>
    /// Creates or upgrades the database, then adds whatever menu rows, shop facts and sample orders
    /// are missing. Existing rows are never changed, so it is safe to run on every start.
    /// </summary>
    public static async Task SeedAsync(
        PizzaDbContext db, TimeProvider clock, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);

        await db.Database.MigrateAsync(cancellationToken);

        var menu = await db.MenuItems.Select(i => new { i.Name, i.Size }).ToListAsync(cancellationToken);
        db.MenuItems.AddRange(
            SampleMenu().Where(item => !menu.Any(m => m.Name == item.Name && m.Size == item.Size)));

        var topics = await db.ShopFacts.Select(f => f.Topic).ToListAsync(cancellationToken);
        db.ShopFacts.AddRange(SampleFacts().Where(fact => !topics.Contains(fact.Topic)));

        var phones = await db.Orders.Select(o => o.Phone).ToListAsync(cancellationToken);
        db.Orders.AddRange(
            SampleOrders(clock.GetUtcNow().UtcDateTime).Where(order => !phones.Contains(order.Phone)));

        await db.SaveChangesAsync(cancellationToken);
    }

    private static MenuItem[] SampleMenu() =>
    [
        .. Pizza("Cheese Pizza", small: 10, medium: 13, large: 16),
        .. Pizza("Chicken Pizza", small: 12, medium: 15, large: 18),
        .. Pizza("Veg Pizza", small: 11, medium: 14, large: 17),
        new() { Name = "Breadsticks", Price = 2 },
        new() { Name = "Chicken Wings", Price = 1.50m },
    ];

    private static ShopFact[] SampleFacts() =>
    [
        new() { Topic = "Pickup and delivery", Detail = "Pickup only. We do not deliver." },
        new() { Topic = "Opening hours", Detail = "Every day, 11 am to 10 pm." },
        new() { Topic = "Payment", Detail = "Pay at the counter when you pick up, by cash or card." },
        new() { Topic = "Sauces", Detail = "Breadsticks and wings can come with marinara or ranch at no extra cost." },
    ];

    private static Order[] SampleOrders(DateTime now) =>
    [
        new()
        {
            CustomerName = "Maria Lopez",
            Phone = "5550100101",
            Status = OrderStatus.ReadyForPickup,
            ReadyInMinutes = 25,
            CreatedUtc = now.AddMinutes(-35),
            Lines = [Line("Veg Pizza", PizzaSize.Large, 1, 17)],
        },
        new()
        {
            CustomerName = "Sam Patel",
            Phone = "5550100102",
            Status = OrderStatus.InProgress,
            ReadyInMinutes = 30,
            CreatedUtc = now.AddMinutes(-10),
            Lines = [Line("Chicken Pizza", PizzaSize.Medium, 2, 15), Line("Chicken Wings", null, 6, 1.50m)],
        },
        new()
        {
            CustomerName = "Chris Kim",
            Phone = "5550100103",
            Status = OrderStatus.PickedUp,
            ReadyInMinutes = 25,
            CreatedUtc = now.AddHours(-3),
            Lines = [Line("Cheese Pizza", PizzaSize.Small, 1, 10), Line("Breadsticks", null, 2, 2)],
        },
    ];

    private static MenuItem[] Pizza(string name, decimal small, decimal medium, decimal large) =>
    [
        new() { Name = name, Size = PizzaSize.Small, Price = small },
        new() { Name = name, Size = PizzaSize.Medium, Price = medium },
        new() { Name = name, Size = PizzaSize.Large, Price = large },
    ];

    private static OrderLine Line(string item, PizzaSize? size, int quantity, decimal unitPrice) =>
        new() { ItemName = item, Size = size, Quantity = quantity, UnitPrice = unitPrice };
}
