namespace PizzaChat.Domain;

public enum PizzaSize
{
    Small,
    Medium,
    Large,
}

public enum OrderStatus
{
    InProgress,
    ReadyForPickup,
    PickedUp,
}

public sealed class MenuItem
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Null for items that come in one size only.</summary>
    public PizzaSize? Size { get; set; }

    public decimal Price { get; set; }
}

/// <summary>One fact about the shop, such as its hours.</summary>
public sealed class ShopFact
{
    public int Id { get; set; }

    public required string Topic { get; set; }

    public required string Detail { get; set; }
}

public sealed class Order
{
    public int Id { get; set; }

    public required string CustomerName { get; set; }

    /// <summary>Ten digits, no formatting.</summary>
    public required string Phone { get; set; }

    public OrderStatus Status { get; set; }

    public bool WantsTextAlert { get; set; }

    public int ReadyInMinutes { get; set; }

    public DateTime CreatedUtc { get; set; }

    /// <summary>
    /// Identifies the confirmation the customer approved, so one approval cannot save two orders.
    /// Null for orders that did not come from the chat.
    /// </summary>
    public Guid? ConfirmationKey { get; set; }

    public List<OrderLine> Lines { get; set; } = [];

    public decimal Total => Lines.Sum(line => line.Quantity * line.UnitPrice);
}

/// <summary>Name and price are copied from the menu so later menu changes do not alter past orders.</summary>
public sealed class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public required string ItemName { get; set; }

    public PizzaSize? Size { get; set; }

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }

    public string? Note { get; set; }
}

/// <summary>A serialized agent session, kept so a conversation survives a page reload or restart.</summary>
public sealed class ChatSessionRecord
{
    public required string Id { get; set; }

    public required string Json { get; set; }

    public DateTime UpdatedUtc { get; set; }
}
