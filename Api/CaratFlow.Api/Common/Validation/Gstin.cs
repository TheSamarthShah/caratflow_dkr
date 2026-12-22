using System.Text.RegularExpressions;

namespace CaratFlow.Api.Common.Validation;

/// <summary>
/// The one GSTIN rule: parties, branches (the master and <c>client set-branch-state</c>) and posting all use it.
/// The first two digits of a GSTIN ARE the GST state code of the registration.
/// </summary>
public static partial class Gstin
{
    /// <summary>A CLEANED, upper-case GSTIN: 2-digit state, 10-character PAN, entity number, 'Z', check character.</summary>
    public static bool IsValid(string gstin) => Pattern().IsMatch(gstin);

    /// <summary>The state code inside a valid GSTIN.</summary>
    public static string StateOf(string gstin) => gstin[..2];

    /// <summary>True when the GSTIN belongs to another state than <paramref name="stateCode"/>. Call it with a valid GSTIN.</summary>
    public static bool ContradictsState(string gstin, string? stateCode) => stateCode is not null && StateOf(gstin) != stateCode;

    // [GeneratedRegex]: the regex is compiled to C# at build time (source generator), no runtime parsing.
    [GeneratedRegex("^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$")]
    private static partial Regex Pattern();
}
