using PizzaChat.Domain;

namespace PizzaChat.Tests;

public sealed class MenuTests
{
    private static readonly Menu Shop = new(
    [
        .. new[] { "Cheese Pizza", "Chicken Pizza", "Veg Pizza", "Breadsticks", "Chicken Wings" }
            .Select(name => new MenuItem { Name = name, Price = 1 }),
    ]);

    [Theory]
    [InlineData("veg pizza", "Veg Pizza")]
    [InlineData("bread sticks", "Breadsticks")]
    [InlineData("breadstick", "Breadsticks")]
    [InlineData("wings", "Chicken Wings")]
    [InlineData("chicken wing", "Chicken Wings")]
    // Three items end with "pizza" and two start with "chicken", so neither word names one item.
    [InlineData("pizza", null)]
    [InlineData("chicken", null)]
    [InlineData("pepperoni pizza", null)]
    [InlineData("pepperoni wings", null)]
    [InlineData("", null)]
    public void A_name_matches_only_one_menu_item(string typed, string? expected) =>
        Assert.Equal(expected, Shop.FindName(typed));
}
