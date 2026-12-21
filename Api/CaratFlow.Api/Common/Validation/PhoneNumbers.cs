using System.Text.RegularExpressions;

namespace CaratFlow.Api.Common.Validation;

/// <summary>
/// The one phone rule, for parties and for walk-ins on a bill. Both must store a number the same way: cash per person
/// per day (section 186) is added up by phone.
/// </summary>
public static partial class PhoneNumbers
{
    /// <summary>Trims and removes spaces, dashes and brackets; blank → null.</summary>
    public static string? Clean(string? phone) =>
        FieldErrors.Clean(phone) is { } p ? Separators().Replace(p, "") : null;

    /// <summary>A CLEANED number: 6 to 15 digits, with or without a leading +.</summary>
    public static bool IsValid(string phone) => Pattern().IsMatch(phone);

    /// <summary>
    /// One text per number, however it was typed: 9876543210, 09876543210, 919876543210 and +919876543210 are the same
    /// phone. Only for comparing; what the customer gave is stored as typed.
    /// </summary>
    public static string Canonical(string phone)
    {
        var digits = (Clean(phone) ?? "").TrimStart('+');
        var number = digits.TrimStart('0'); // 0 (trunk) and 00 (international) prefixes
        return number.Length == 0 ? digits : IsIndian(number) ? number[2..] : number;
    }

    /// <summary>
    /// Every stored form of <paramref name="phone"/>, for <c>cust_phone = ANY(...)</c>: an exact match can use the
    /// index on (cust_phone, invoice_date), a function around the column could not.
    /// </summary>
    public static string[] Spellings(string phone)
    {
        var number = Canonical(phone);
        string[] prefixes = number.Length == 10 ? ["", "0", "00", "91", "091", "0091"] : ["", "0", "00"];
        return prefixes.SelectMany(p => new[] { p + number, "+" + p + number }).ToArray();
    }

    /// <summary>Country code 91 and a 10-digit number.</summary>
    private static bool IsIndian(string number) => number.Length == 12 && number.StartsWith("91", StringComparison.Ordinal);

    [GeneratedRegex(@"^\+?[0-9]{6,15}$")]
    private static partial Regex Pattern();

    [GeneratedRegex(@"[\s\-()]")]
    private static partial Regex Separators();
}
