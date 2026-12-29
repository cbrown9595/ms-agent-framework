using Microsoft.EntityFrameworkCore;
using PizzaChat.Domain;

namespace PizzaChat.Tests;

public sealed class DbSeederTests
{
    [Fact]
    public async Task Seeding_again_adds_only_what_is_missing()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var shop = await TestShop.CreateAsync();
        await using var db = shop.OpenDatabase();

        db.MenuItems.Remove(await db.MenuItems.SingleAsync(i => i.Name == "Breadsticks", cancellation));
        (await db.MenuItems.SingleAsync(i => i.Name == "Chicken Wings", cancellation)).Price = 2.25m;
        await db.SaveChangesAsync(cancellation);

        await DbSeeder.SeedAsync(db, TimeProvider.System, cancellation);

        Assert.Equal(11, await db.MenuItems.CountAsync(cancellation));
        Assert.Equal(TestShop.SeededOrders, await db.Orders.CountAsync(cancellation));
        Assert.Equal(2.25m, (await db.MenuItems.SingleAsync(i => i.Name == "Chicken Wings", cancellation)).Price);
    }
}
