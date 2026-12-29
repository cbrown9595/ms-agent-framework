namespace PizzaChat.Domain;

public static class PhoneNumber
{
    /// <summary>Returns the ten digits of a US phone number, or null if the text is not one.</summary>
    public static string? Normalize(string? text)
    {
        var digits = new string((text ?? string.Empty).Where(char.IsAsciiDigit).ToArray());

        if (digits.Length == 11 && digits[0] == '1')
        {
            digits = digits[1..];
        }

        return digits.Length == 10 ? digits : null;
    }

    public static string Format(string tenDigits)
    {
        ArgumentNullException.ThrowIfNull(tenDigits);

        return tenDigits.Length == 10 ? $"{tenDigits[..3]}-{tenDigits[3..6]}-{tenDigits[6..]}" : tenDigits;
    }
}
