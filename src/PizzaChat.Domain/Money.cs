using System.Globalization;

namespace PizzaChat.Domain;

public static class Money
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Formats as US dollars whatever the server's locale is, dropping ".00".</summary>
    public static string Format(decimal amount) =>
        amount.ToString(amount == decimal.Truncate(amount) ? "C0" : "C2", Us);
}
