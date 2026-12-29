namespace PizzaChat.Domain;

public sealed record CartLine(string ItemName, PizzaSize? Size, int Quantity, decimal UnitPrice, string? Note)
{
    public decimal Amount => Quantity * UnitPrice;

    public string Describe()
    {
        var size = Size is { } s ? $"{s.ToString().ToLowerInvariant()} " : string.Empty;
        var note = Note is null ? string.Empty : $" ({Note})";
        return $"{Quantity} x {size}{ItemName}{note}";
    }
}

/// <summary>
/// The items of an order that has not been placed yet. It is plain data so the agent session that
/// holds it can be serialized.
/// </summary>
public sealed class Cart
{
    public const int MaxQuantity = 50;

    public List<CartLine> Lines { get; init; } = [];

    public bool IsEmpty => Lines.Count == 0;

    public decimal Total => Lines.Sum(l => l.Amount);

    /// <summary>
    /// Returns false, changing nothing, if the quantity is not positive or would take the item past the limit.
    /// The limit is per item and size, however many lines with different notes it is spread over.
    /// </summary>
    public bool TryAdd(CartLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        var already = Lines.Where(l => l.ItemName == line.ItemName && l.Size == line.Size).Sum(l => l.Quantity);

        if (line.Quantity < 1 || line.Quantity > MaxQuantity - already)
        {
            return false;
        }

        var index = Lines.FindIndex(l =>
            l.ItemName == line.ItemName && l.Size == line.Size && l.Note == line.Note);

        if (index < 0)
        {
            Lines.Add(line);
        }
        else
        {
            Lines[index] = Lines[index] with { Quantity = Lines[index].Quantity + line.Quantity };
        }

        return true;
    }

    /// <summary>
    /// Removes an item from every line it is on. A null size matches any size, and a null quantity removes all
    /// of it; otherwise the lines added last go first. Returns false when nothing was removed.
    /// </summary>
    public bool Remove(string itemName, PizzaSize? size, int? quantity)
    {
        if (quantity < 1)
        {
            return false;
        }

        var remaining = quantity ?? int.MaxValue;
        var removed = false;

        for (var index = Lines.Count - 1; index >= 0 && remaining > 0; index--)
        {
            var line = Lines[index];

            if (line.ItemName != itemName || (size is not null && line.Size != size))
            {
                continue;
            }

            var taken = Math.Min(remaining, line.Quantity);

            if (taken == line.Quantity)
            {
                Lines.RemoveAt(index);
            }
            else
            {
                Lines[index] = line with { Quantity = line.Quantity - taken };
            }

            remaining -= taken;
            removed = true;
        }

        return removed;
    }

    /// <summary>
    /// Gives an item a new note, or none, joining lines that then match. A null size matches any size.
    /// Returns false when nothing matched.
    /// </summary>
    public bool ChangeNote(string itemName, PizzaSize? size, string? note)
    {
        var matching = Lines.Where(l => l.ItemName == itemName && (size is null || l.Size == size)).ToList();

        if (matching.Count == 0)
        {
            return false;
        }

        var position = Lines.IndexOf(matching[0]);
        Lines.RemoveAll(matching.Contains);
        Lines.InsertRange(position, matching
            .GroupBy(l => l.Size)
            .Select(group => group.First() with { Quantity = group.Sum(l => l.Quantity), Note = note }));

        return true;
    }

    public void Clear() => Lines.Clear();
}
