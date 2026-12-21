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

    [GeneratedRegex(@"^\+?[0-9]{6,15}$")]
    private static partial Regex Pattern();

    [GeneratedRegex(@"[\s\-()]")]
    private static partial Regex Separators();
}
