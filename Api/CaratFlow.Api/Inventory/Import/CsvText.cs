using System.Text;

namespace CaratFlow.Api.Inventory.Import;

/// <param name="No">The row number Excel shows: the header is 1, and a line break inside quotes doesn't count.</param>
/// <param name="Cells">Trimmed.</param>
public sealed record CsvRow(int No, string[] Cells)
{
    public bool IsEmpty => Array.TrueForAll(Cells, c => c.Length == 0);
}

/// <summary>Something wrong with the file itself. <c>Row</c> null: the whole file.</summary>
public sealed record CsvFault(int? Row, string Code);

/// <summary>
/// Our own small CSV reader (RFC 4180: commas or semicolons, quotes, doubled quotes, line breaks inside quotes). It refuses
/// where a friendlier one would guess: bytes that are not UTF-8, a header with both separators, a quote in a strange place.
/// Knows nothing about stock.
/// </summary>
public static class CsvText
{
    /// <summary>Strict: a byte that is no UTF-8 throws. The default decoder would silently put U+FFFD there.</summary>
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static (string? Text, CsvFault? Fault) Decode(ReadOnlySpan<byte> bytes)
    {
        // "PK" starts every .xlsx (a zip); D0 CF 11 E0 an old .xls. UTF-16 is Excel's "Unicode Text".
        if (bytes.StartsWith("PK\x03\x04"u8) || bytes.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0])) return (null, new(null, ImportCodes.IsExcel));
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        try
        {
            var text = Utf8.GetString(bytes);
            // A NUL is valid UTF-8, but in a text file it means UTF-16 without a BOM.
            return text.Contains('\0') ? (null, new(null, ImportCodes.NotUtf8)) : (text, null);
        }
        catch (DecoderFallbackException)
        {
            return (null, new(null, ImportCodes.NotUtf8));
        }
    }

    /// <summary>All rows, the header first. Stops after <paramref name="maxRows"/> + 1 filled rows under the header.</summary>
    public static (List<CsvRow> Rows, List<CsvFault> Faults) Read(string text, int maxRows)
    {
        var rows = new List<CsvRow>();
        var faults = new List<CsvFault>();
        if (Separator(text) is not { } separator)
        {
            faults.Add(new(1, ImportCodes.NoSeparator));
            return (rows, faults);
        }

        var cells = new List<string>();
        var cell = new StringBuilder();
        int row = 1, filled = 0, at = 0;
        var strayInRow = false;
        while (at < text.Length)
        {
            // One cell. Quoted only when the quote is its very first character, as every program writes it.
            if (text[at] == '"')
            {
                at++;
                while (true)
                {
                    if (at >= text.Length)
                    {
                        faults.Add(new(row, ImportCodes.OpenQuote)); // everything after it would be one cell: stop here
                        return (rows, faults);
                    }
                    if (text[at] != '"') { cell.Append(text[at++]); continue; }
                    if (at + 1 < text.Length && text[at + 1] == '"') { cell.Append('"'); at += 2; continue; }
                    at++;
                    break;
                }
                while (at < text.Length && text[at] == ' ') at++;
                if (at < text.Length && text[at] != separator && text[at] is not ('\r' or '\n')) strayInRow = true;
            }
            while (at < text.Length && text[at] != separator && text[at] is not ('\r' or '\n'))
            {
                if (text[at] == '"') strayInRow = true;
                cell.Append(text[at++]);
            }
            cells.Add(cell.ToString().Trim());
            cell.Clear();

            if (at < text.Length && text[at] == separator)
            {
                at++;
                if (at < text.Length) continue;
                cells.Add(""); // the file ends with a separator: one more empty cell
            }
            else if (at < text.Length)
            {
                at += text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n' ? 2 : 1;
            }

            var done = new CsvRow(row, [.. cells]);
            cells.Clear();
            rows.Add(done);
            if (strayInRow) faults.Add(new(row, ImportCodes.StrayQuote));
            strayInRow = false;
            if (row > 1 && !done.IsEmpty && ++filled > maxRows) return (rows, faults);
            row++;
        }
        return (rows, faults);
    }

    /// <summary>
    /// The one separator of the header line. Our column names contain neither, so both or none means that this is not a file
    /// we can read, and the data rows (where <c>1,5</c> may stand in a semicolon file) are never counted.
    /// </summary>
    private static char? Separator(string text)
    {
        var end = text.AsSpan().IndexOfAny('\r', '\n');
        var header = end < 0 ? text.AsSpan() : text.AsSpan(0, end);
        return (header.Contains(','), header.Contains(';')) switch { (true, false) => ',', (false, true) => ';', _ => null };
    }
}
