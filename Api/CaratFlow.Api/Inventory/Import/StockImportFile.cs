using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Exceptions;

namespace CaratFlow.Api.Inventory.Import;

/// <summary>One problem before its text is looked up. <c>Row</c> null: the whole file. <c>Value</c>: what stands in the file.</summary>
public sealed record RawProblem(int? Row, string? Column, string? Value, string Code, object? Params = null);

/// <summary>A stone group of a row; <c>Group</c> is 1 to 3, as in the column names.</summary>
public sealed record ImportStone(int Group, string? Type, int? Pieces, decimal? Weight, string? Unit, decimal? Rate, decimal? Amount);

/// <summary>A row as read: every cell understood or reported, nothing looked up yet.</summary>
public sealed class ImportRow
{
    public required int No { get; init; }
    public string? TagNo { get; set; }
    public string? Category { get; set; }
    public string? Purity { get; set; }
    public decimal? GrossWt { get; set; }
    public decimal? StoneWt { get; set; }
    public decimal? NetWt { get; set; }
    public decimal? FineWt { get; set; }
    public string? MakingType { get; set; }
    public decimal? MakingValue { get; set; }
    public List<string> Huids { get; set; } = [];
    public string? Supplier { get; set; }
    public decimal? Cost { get; set; }
    public DateOnly? ReceivedOn { get; set; }
    public string? Remarks { get; set; }
    public List<ImportStone> Stones { get; } = [];
    /// <summary>The cells as they stand in the file, for the problem list.</summary>
    public Dictionary<string, string> Cells { get; } = new(StringComparer.Ordinal);
    /// <summary>Columns that already have a problem: no second message about the same cell.</summary>
    public HashSet<string> BadColumns { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// The file's columns, and what a cell may look like. Pure: no database, no clock but the day passed in. Refuses instead of
/// guessing: every cell that can be read in two ways is a problem.
/// </summary>
public sealed partial class StockImportFile
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxRows = 10_000;
    public const int MaxStones = 3;

    /// <summary>In the order of the template. The screen and the template read this list; there is no second one.</summary>
    public static readonly IReadOnlyList<string> Columns =
    [
        "tag_no", "category", "purity", "gross_wt", "stone_wt", "net_wt", "fine_wt", "making_type", "making_value", "huid",
        "supplier", "cost", "received_on", "remarks",
        .. Enumerable.Range(1, MaxStones).SelectMany(n => new[]
            { $"stone{n}_type", $"stone{n}_pieces", $"stone{n}_weight", $"stone{n}_unit", $"stone{n}_rate", $"stone{n}_amount" }),
    ];
    public static readonly IReadOnlyList<string> Required = ["category", "purity", "gross_wt"];

    public List<ImportRow> Rows { get; } = [];
    public List<RawProblem> Problems { get; } = [];
    public int EmptyRows { get; private set; }
    /// <summary>False: the file could not be read as a table with our columns, so its rows were not looked at.</summary>
    public bool Readable { get; private set; }

    public static StockImportFile Read(ReadOnlySpan<byte> bytes, DateOnly today, bool withCost)
    {
        var file = new StockImportFile();
        if (bytes.Length > MaxBytes) return file.Refuse(ImportCodes.TooBig, new { mb = MaxBytes / 1024 / 1024 });
        var (text, fault) = CsvText.Decode(bytes);
        if (fault is not null) return file.Refuse(fault.Code);
        if (string.IsNullOrWhiteSpace(text)) return file.Refuse(ImportCodes.Empty);

        var (rows, faults) = CsvText.Read(text, MaxRows);
        file.Problems.AddRange(faults.Select(f => new RawProblem(f.Row, null, null, f.Code)));
        if (rows.Count == 0) return file;
        if (rows.Skip(1).Count(r => !r.IsEmpty) > MaxRows) return file.Refuse(ImportCodes.TooManyRows, new { max = MaxRows });
        if (file.ReadHeader(rows, withCost) is not { } columns) return file;

        file.Readable = true;
        foreach (var row in rows.Skip(1))
        {
            if (row.IsEmpty) file.EmptyRows++;
            else file.Rows.Add(file.ReadRow(row, columns, today));
        }
        if (file.Rows.Count == 0 && file.Problems.Count == 0) file.Problems.Add(new(null, null, null, ImportCodes.Empty));
        return file;
    }

    /// <summary>
    /// SHA-256 of what the rows say, in any order: the same file under another name, sorted, saved again or with a comparing
    /// column left out is the same file. No ids and no database, so it is the same tomorrow. Meaningless with problems.
    /// </summary>
    public string ContentHash()
    {
        var lines = Rows.Select(r => string.Join('\u001f', // a control character: ReadRow refuses it inside a cell
        [
            r.TagNo, r.Category?.ToUpperInvariant(), r.Purity?.ToUpperInvariant(), Text(r.GrossWt), r.MakingType, Text(r.MakingValue),
            string.Join(' ', r.Huids.Order(StringComparer.Ordinal)), r.Supplier?.ToUpperInvariant(), Text(r.Cost),
            r.ReceivedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), r.Remarks,
            .. r.Stones.SelectMany(s => new[] { s.Type?.ToUpperInvariant(), s.Pieces?.ToString(CultureInfo.InvariantCulture), Text(s.Weight), s.Unit, Text(s.Rate), Text(s.Amount) }),
        ])).Order(StringComparer.Ordinal);
        return Hash(lines);
    }

    /// <summary>A number in one spelling: 5, 5.0 and 5.000 are the same weight.</summary>
    internal static string? Text(decimal? value) => value?.ToString("0.############", CultureInfo.InvariantCulture);

    internal static string Hash(IEnumerable<string> lines) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001e', lines))));

    /// <summary>
    /// Old numbers of digits only, when none of them starts with 0: a spreadsheet that opened the CSV may have made 42 out of
    /// 00042, and the scan box would never find the label. One with a zero in front proves that the zeros survived.
    /// Null: nothing to say. The example is the shortest, the one that lost most.
    /// </summary>
    public (int Count, string Example)? ZerosMayBeLost()
    {
        var digits = Rows.Where(r => r.TagNo is not null && r.TagNo.All(char.IsAsciiDigit)).Select(r => r.TagNo!).ToList();
        // MinBy gives the first of several equally short ones.
        return digits.Count == 0 || digits.Exists(n => n[0] == '0') ? null : (digits.Count, digits.MinBy(n => n.Length)!);
    }

    // ---- header ----------------------------------------------------------------------------------------------------

    private StockImportFile Refuse(string code, object? parameters = null)
    {
        Problems.Add(new(null, null, null, code, parameters));
        return this;
    }

    /// <summary>The column of each cell (null: an empty column at the edge, as Excel likes to leave). Null: refused.</summary>
    private string?[]? ReadHeader(List<CsvRow> rows, bool withCost)
    {
        var before = Problems.Count;
        var header = rows[0].Cells;
        var columns = new string?[header.Length];
        for (var i = 0; i < header.Length; i++)
        {
            var name = header[i].ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            if (name.Length == 0)
            {
                // Without a name it may only be empty: its values would vanish without a word.
                if (rows.Skip(1).Any(r => i < r.Cells.Length && r.Cells[i].Length > 0))
                    Problems.Add(new(1, null, null, ImportCodes.ColumnUnknown, new { column = $"({i + 1})" }));
            }
            else if (!Columns.Contains(name)) Problems.Add(new(1, null, Cut(header[i]), ImportCodes.ColumnUnknown, new { column = Cut(header[i]) }));
            else if (columns.Contains(name)) Problems.Add(new(1, name, null, ImportCodes.ColumnTwice, new { column = name }));
            else columns[i] = name;
        }
        foreach (var name in Required.Where(c => !columns.Contains(c)))
            Problems.Add(new(1, name, null, ImportCodes.ColumnMissing, new { column = name }));
        if (!withCost && columns.Contains("cost")) Problems.Add(new(1, "cost", null, ImportCodes.CostNotAllowed));
        return Problems.Count == before ? columns : null;
    }

    // ---- one row ---------------------------------------------------------------------------------------------------

    private ImportRow ReadRow(CsvRow source, string?[] columns, DateOnly today)
    {
        var row = new ImportRow { No = source.No };
        // Fewer cells than columns is normal: Excel leaves out empty cells at the end of a row. More filled ones is a comma
        // that should have been in quotes: every value after it stands in the wrong column.
        if (source.Cells.Skip(columns.Length).Any(c => c.Length > 0))
        {
            Problems.Add(new(row.No, null, null, ImportCodes.TooManyCells, new { cells = source.Cells.Length, columns = columns.Length }));
            foreach (var c in Columns) row.BadColumns.Add(c);
            return row;
        }

        for (var i = 0; i < Math.Min(columns.Length, source.Cells.Length); i++)
        {
            if (columns[i] is not { } column || source.Cells[i].Length == 0) continue;
            var value = source.Cells[i];
            row.Cells[column] = value;
            // The other CSV format of Excel ("CSV", not "CSV UTF-8") writes a ? for every letter it does not have.
            if (value.Contains('?') && value.All(c => c == '?' || char.IsWhiteSpace(c))) Bad(row, column, ImportCodes.LettersLost);
            else if (value.Any(c => char.IsControl(c) && !(column == "remarks" && c is '\r' or '\n' or '\t'))) Bad(row, column, ImportCodes.ControlCharacter);
        }

        row.TagNo = TagNo(row);
        row.Category = Cell(row, "category");
        row.Purity = Cell(row, "purity");
        row.GrossWt = Number(row, "gross_wt");
        row.StoneWt = Number(row, "stone_wt");
        row.NetWt = Number(row, "net_wt");
        row.FineWt = Number(row, "fine_wt");
        row.MakingType = OneOf(row, "making_type", Masters.MakingTypes.All, ImportCodes.MakingUnknown);
        row.MakingValue = Number(row, "making_value");
        row.Huids = Huids(row);
        row.Supplier = Cell(row, "supplier");
        row.Cost = Number(row, "cost");
        row.ReceivedOn = Date(row, "received_on", today);
        row.Remarks = Cell(row, "remarks");
        for (var n = 1; n <= MaxStones; n++)
        {
            var p = $"stone{n}_";
            if (!row.Cells.Keys.Any(k => k.StartsWith(p, StringComparison.Ordinal))) continue;
            row.Stones.Add(new ImportStone(n, Cell(row, p + "type"), Whole(row, p + "pieces"), Number(row, p + "weight"),
                OneOf(row, p + "unit", Masters.StoneUnits.All, ImportCodes.UnitUnknown), Number(row, p + "rate"), Number(row, p + "amount")));
        }
        return row;
    }

    private void Bad(ImportRow row, string column, string code, object? parameters = null)
    {
        if (row.BadColumns.Add(column)) Problems.Add(new(row.No, column, Cut(row.Cells.GetValueOrDefault(column)), code, parameters));
    }

    internal static string? Cut(string? value) => value is { Length: > 60 } ? value[..59] + "…" : value;

    /// <summary>The cell, or null when it is empty or already has a problem.</summary>
    private static string? Cell(ImportRow row, string column) =>
        row.BadColumns.Contains(column) ? null : row.Cells.GetValueOrDefault(column);

    private string? OneOf(ImportRow row, string column, IReadOnlyCollection<string> allowed, string code)
    {
        if (Cell(row, column)?.ToUpperInvariant() is not { } value) return null;
        if (allowed.Contains(value)) return value;
        Bad(row, column, code);
        return null;
    }

    /// <summary>
    /// Digits and at most one point. A comma is refused, whatever it may mean: 1,234 is 1.234 g in one country and 1234 g in
    /// another. Too many decimals are left to the tag rules, which refuse them.
    /// </summary>
    private decimal? Number(ImportRow row, string column)
    {
        if (Cell(row, column) is not { } value) return null;
        if (NumberPattern().IsMatch(value)) return decimal.Parse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        Bad(row, column, value.Contains(',') ? ImportCodes.NumberComma : ExcelNumber().IsMatch(value) ? ImportCodes.ExcelChanged : ImportCodes.NumberInvalid);
        return null;
    }

    private int? Whole(ImportRow row, string column)
    {
        if (Number(row, column) is not { } value) return null;
        if (value == decimal.Truncate(value) && value <= int.MaxValue) return (int)value;
        Bad(row, column, ImportCodes.NumberInvalid);
        return null;
    }

    /// <summary>
    /// Day first (as everywhere in the app) or the ISO form. 12/25/2025 can only be month first, so the file is not what it
    /// should be; 03/04/2025 can't be told apart, which is why the check also shows the oldest and the newest date.
    /// </summary>
    private DateOnly? Date(ImportRow row, string column, DateOnly today)
    {
        if (Cell(row, column) is not { } value) return null;
        var iso = IsoDate().Match(value);
        var match = iso.Success ? iso : DayFirstDate().Match(value);
        if (match.Success)
        {
            int Part(string name) => int.Parse(match.Groups[name].ValueSpan, CultureInfo.InvariantCulture);
            var (day, month, year) = (Part("d"), Part("m"), Part("y"));
            if (IsDate(year, month, day))
            {
                var date = new DateOnly(year, month, day);
                if (date <= today) return date;
                Bad(row, column, ImportCodes.DateFuture);
                return null;
            }
            if (!iso.Success && IsDate(year, day, month)) { Bad(row, column, ImportCodes.DateMonthFirst); return null; }
        }
        Bad(row, column, ImportCodes.DateInvalid);
        return null;

        static bool IsDate(int y, int m, int d) => y >= 1950 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m);
    }

    /// <summary>
    /// The shop's old number, in capitals (AGENTS.md: rg42 and RG42 are one piece). Plain ASCII letters, digits and - / .
    /// only: it must fit a barcode and be found by the scan box.
    /// </summary>
    private string? TagNo(ImportRow row)
    {
        const string column = "tag_no";
        if (Cell(row, column) is not { } value) return null;
        if (IsExcelChanged(value)) { Bad(row, column, ImportCodes.ExcelChanged); return null; }
        var no = value.ToUpperInvariant();
        if (!TagNoPattern().IsMatch(no)) { Bad(row, column, ImportCodes.TagNoInvalid); return null; }
        if (no == TagNumbers.PrinterTest) { Bad(row, column, ImportCodes.TagNoTest); return null; }
        if (TagNumbers.OwnShape(no) is { Digits: > TagNumbers.MaxDigits }) { Bad(row, column, ImportCodes.TagNoTooLarge); return null; }
        return no;
    }

    /// <summary>One or more HUIDs with blanks between them. Their format is the tag rules' business.</summary>
    private List<string> Huids(ImportRow row)
    {
        if (Cell(row, "huid") is not { } value) return [];
        if (IsExcelChanged(value)) { Bad(row, "huid", ImportCodes.ExcelChanged); return []; }
        return [.. value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Tags.TagService.NormalizeHuid)];
    }

    private static bool IsExcelChanged(string value) => ExcelNumber().IsMatch(value) || ExcelDate().IsMatch(value);

    // [0-9], not \d: \d also matches Gujarati digits, which decimal.Parse can't read. \z, not $: $ allows a line break after it.
    [GeneratedRegex(@"^[0-9]{1,20}(\.[0-9]{1,9})?\z")]
    private static partial Regex NumberPattern();
    /// <summary>1.00E+05: what Excel makes of a HUID such as 100E03. No HUID has a + or a -, so nothing real is refused.</summary>
    [GeneratedRegex(@"^[0-9]([.,][0-9]+)?E[+-][0-9]+\z", RegexOptions.IgnoreCase)]
    private static partial Regex ExcelNumber();
    /// <summary>01-Feb or Feb-12: what Excel makes of 1-2 and 2-12.</summary>
    [GeneratedRegex(@"^([0-9]{1,2}-(JAN|FEB|MAR|APR|MAY|JUN|JUL|AUG|SEP|OCT|NOV|DEC)|(JAN|FEB|MAR|APR|MAY|JUN|JUL|AUG|SEP|OCT|NOV|DEC)-[0-9]{2})\z", RegexOptions.IgnoreCase)]
    private static partial Regex ExcelDate();
    [GeneratedRegex(@"^(?<y>[0-9]{4})-(?<m>[0-9]{2})-(?<d>[0-9]{2})\z")]
    private static partial Regex IsoDate();
    [GeneratedRegex(@"^(?<d>[0-9]{1,2})(?<s>[/-])(?<m>[0-9]{1,2})\k<s>(?<y>[0-9]{4})\z")]
    private static partial Regex DayFirstDate();
    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9./-]{0,19}\z")]
    private static partial Regex TagNoPattern();
}

/// <summary>
/// When could an old number meet one of ours? Ours are 1 to 6 letters and the counter with at least 5 digits
/// (<see cref="Tags.TagRepository.NextTagNoAsync"/>): RG00042, RG100000, never RG0100000. An old number of that shape moves the
/// prefix's counter to at least itself, so the counter can never come to it; any other shape it can never make.
/// </summary>
public static partial class TagNumbers
{
    /// <summary>The code on the label printer's test label (label-layout.ts, TEST_CODE): scanning one must never find a piece.</summary>
    public const string PrinterTest = "TEST";
    /// <summary>A counter moved to a 13-digit number would leave no room (tag_no has 20 characters).</summary>
    public const int MaxDigits = 12;
    /// <summary>An old number that alone moves a counter further than this is shown as a warning: maybe a typing mistake.</summary>
    public const int JumpWarning = 1_000;

    public readonly record struct Shape(string Prefix, long No, int Digits);

    /// <summary>Prefix and number when our own counter could make this number, now or later; else null.</summary>
    public static Shape? OwnShape(string tagNo)
    {
        var match = Own().Match(tagNo);
        if (!match.Success) return null;
        var digits = match.Groups["n"].Value;
        // Beyond MaxDigits the value doesn't matter (refused) and may not fit a long.
        var no = digits.Length > MaxDigits ? long.MaxValue : long.Parse(digits, CultureInfo.InvariantCulture);
        return no == 0 ? null : new Shape(match.Groups["p"].Value, no, digits.Length); // the counter starts at 1
    }

    [GeneratedRegex(@"^(?<p>[A-Z]{1,6})(?<n>[0-9]{5}|[1-9][0-9]{5,})\z")]
    private static partial Regex Own();
}
