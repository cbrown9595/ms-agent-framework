using PizzaChat.Domain;

namespace PizzaChat.Tests;

public sealed class CartTests
{
    private static CartLine Sticks(int quantity, string? note = null) => new("Breadsticks", null, quantity, 2, note);

    private static CartLine Cheese(PizzaSize size) => new("Cheese Pizza", size, 1, 10, null);

    [Fact]
    public void The_limit_counts_an_item_across_its_notes()
    {
        var cart = new Cart();

        Assert.True(cart.TryAdd(Sticks(Cart.MaxQuantity - 1)));
        Assert.False(cart.TryAdd(Sticks(2, "ranch")));
        Assert.True(cart.TryAdd(Sticks(1, "ranch")));
        Assert.False(cart.TryAdd(Sticks(int.MaxValue)));
        Assert.Equal(Cart.MaxQuantity, cart.Lines.Sum(l => l.Quantity));
    }

    [Fact]
    public void Removing_without_a_quantity_takes_every_line_of_the_item()
    {
        var cart = new Cart { Lines = [Cheese(PizzaSize.Medium), Sticks(2), Cheese(PizzaSize.Large)] };

        Assert.True(cart.Remove("Cheese Pizza", null, null));

        Assert.Equal("Breadsticks", Assert.Single(cart.Lines).ItemName);
        Assert.False(cart.Remove("Cheese Pizza", null, null));
    }

    [Fact]
    public void Removing_a_quantity_carries_on_to_the_next_line()
    {
        var cart = new Cart { Lines = [Sticks(3), Sticks(2, "ranch")] };

        Assert.True(cart.Remove("Breadsticks", null, 4));

        Assert.Equal(Sticks(1), Assert.Single(cart.Lines));
    }

    [Fact]
    public void Changing_a_note_joins_the_lines_that_then_match()
    {
        var cart = new Cart { Lines = [Sticks(3), Cheese(PizzaSize.Large), Sticks(2, "ranch")] };

        Assert.True(cart.ChangeNote("Breadsticks", null, "marinara"));

        Assert.Equal([Sticks(5, "marinara"), Cheese(PizzaSize.Large)], cart.Lines);
        Assert.False(cart.ChangeNote("Chicken Wings", null, "ranch"));
    }
}
