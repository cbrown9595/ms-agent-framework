namespace PizzaChat.Domain;

/// <summary>Read-only view of the menu rows.</summary>
public sealed class Menu(IReadOnlyList<MenuItem> items)
{
    public IReadOnlyList<MenuItem> Items { get; } = items;

    public IReadOnlyList<string> Names { get; } = items.Select(i => i.Name).Distinct().ToList();

    /// <summary>
    /// The menu's own spelling of an item name, or null if there is no such item. Case, spaces and a plural
    /// "s" do not matter, and the last word is enough when only one item ends with it: "wings".
    /// </summary>
    public string? FindName(string? name)
    {
        var wanted = Key(name);

        if (Names.FirstOrDefault(n => Key(n) == wanted) is { } exact)
        {
            return exact;
        }

        return Names.Where(n => Key(n.Split(' ')[^1]) == wanted).ToList() is [var only] ? only : null;
    }

    private static string Key(string? text) =>
        string.Concat((text ?? string.Empty).Where(char.IsLetterOrDigit)).ToUpperInvariant().TrimEnd('S');

    public bool HasSizes(string name) => Items.Any(i => i.Name == name && i.Size is not null);

    public decimal PriceOf(string name, PizzaSize? size) =>
        Items.Single(i => i.Name == name && i.Size == size).Price;
}
