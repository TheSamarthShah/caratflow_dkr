using System.Text;

namespace CaratFlow.Api.Inventory.Counts;

/// <summary>
/// What a scanner or a person put into the box, made storable. One spelling per piece, so <c>rg00042</c> and
/// <c>RG00042</c> are one code for the unique index (migration 119). Never an error: a wedge scanner can send anything
/// (two labels glued together, a customer's QR code), and that is an unknown code, not a failed request.
/// </summary>
public static class StockCountCodes
{
    /// <summary>inventory.tag.tag_no is VARCHAR(20): anything longer can't be a tag number.</summary>
    public const int MaxTagNo = 20;
    public const int MaxStored = 40;

    /// <summary>The code as read and the code as compared, or null when nothing readable is left.</summary>
    public static (string Read, string Code)? Clean(string? raw)
    {
        var text = new StringBuilder();
        foreach (var c in raw ?? "")
        {
            if (char.IsControl(c)) continue;                    // PostgreSQL text can't hold NUL; a scanner's Tab is no code
            text.Append(char.IsSurrogate(c) ? '?' : c);         // an emoji cut in half is not valid UTF-8
        }
        var read = text.ToString().Trim();
        if (read.Length == 0) return null;
        // The mark keeps a cut text longer than any tag number: "RG00042" + 40 blanks + "X" must not become RG00042.
        if (read.Length > MaxStored) read = read[..(MaxStored - 1)] + "…";
        return (read, read.ToUpperInvariant());
    }
}
