using System.Text;
using CaratFlow.Api.Inventory.Import;

namespace CaratFlow.Api.Tests;

/// <summary>The CSV reader and the cell formats of a stock import (D25). Pure: no database.</summary>
public sealed class StockImportFileTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);
    private const string Head = "category,purity,gross_wt";

    private static StockImportFile Read(string text, bool cost = true) => StockImportFile.Read(Encoding.UTF8.GetBytes(text), Today, cost);
    private static List<(int?, string?, string)> Problems(StockImportFile f) => f.Problems.Select(p => (p.Row, p.Column, p.Code)).ToList();
    private static ImportRow One(string head, string row)
    {
        var file = Read($"{head}\n{row}");
        Assert.Empty(file.Problems);
        return Assert.Single(file.Rows);
    }
    /// <summary>The one problem of a cell in row 2.</summary>
    private static string Refused(string column, string value)
    {
        var file = Read($"{Head},{column}\nRING,22K,5,\"{value}\"");
        var p = Assert.Single(file.Problems);
        Assert.Equal((2, column), (p.Row, p.Column));
        return p.Code;
    }

    // ---- the file ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("category,purity,gross_wt,remarks\r\nRING,22K,5.5,ok\r\n")]
    [InlineData("\uFEFFcategory;purity;gross_wt;remarks\nRING;22K;5.5;ok")]
    [InlineData("\"category\",\"purity\",\"gross_wt\",\"remarks\"\r\"RING\",\"22K\",\"5.5\",\"ok\"\r")]
    [InlineData("Remarks, Category ,PURITY,Gross Wt,,\nok, RING ,22K, 5.5 ,,\n,,,\n\n")]
    public void Every_usual_way_to_write_a_csv_reads_the_same(string text)
    {
        var file = Read(text);
        Assert.Empty(file.Problems);
        var row = Assert.Single(file.Rows);
        Assert.Equal((2, "RING", "22K", 5.5m, "ok"), (row.No, row.Category, row.Purity, row.GrossWt, row.Remarks));
    }

    [Fact]
    public void Quotes_hold_separators_quotes_and_line_breaks_and_rows_count_as_in_excel()
    {
        var file = Read($"{Head},remarks\nRING,22K,5,\"a, \"\"b\"\"\nc\"\nRING,22K,x,\n");
        Assert.Equal("a, \"b\"\nc", file.Rows[0].Remarks);
        Assert.Equal([(3, "gross_wt", ImportCodes.NumberInvalid)], Problems(file)); // line 4 of the text, row 3 in Excel
    }

    [Fact]
    public void Gujarati_and_Hindi_stay_as_they_are()
    {
        Assert.Equal("જૂની વીંટી अंगूठी", One($"{Head},remarks", "RING,22K,5,જૂની વીંટી अंगूठी").Remarks);
        Assert.Equal("why?", One($"{Head},remarks", "RING,22K,5,why?").Remarks);
        Assert.Equal(ImportCodes.LettersLost, Refused("remarks", "???? ??"));
    }

    [Theory]
    [InlineData("", ImportCodes.Empty)]
    [InlineData("category,purity,gross_wt\n\n,,\n", ImportCodes.Empty)]
    [InlineData("category\nRING", ImportCodes.NoSeparator)]
    [InlineData("category;purity,gross_wt\nRING;22K,5", ImportCodes.NoSeparator)]
    [InlineData("category,purity\nRING,22K", ImportCodes.ColumnMissing)]
    [InlineData("category,purity,gross_wt,colour\nRING,22K,5,red", ImportCodes.ColumnUnknown)]
    [InlineData("category,purity,gross_wt,\nRING,22K,5,red", ImportCodes.ColumnUnknown)]
    [InlineData("category,purity,gross_wt,Purity\nRING,22K,5,22K", ImportCodes.ColumnTwice)]
    [InlineData("category,purity,gross_wt\nRING,22K,5,red", ImportCodes.TooManyCells)]
    [InlineData("category,purity,gross_wt\nRING,\"22K,5", ImportCodes.OpenQuote)]
    [InlineData("category,purity,gross_wt\nRI\"NG,22K,5", ImportCodes.StrayQuote)]
    [InlineData("category,purity,gross_wt\n\"RI\"NG,22K,5", ImportCodes.StrayQuote)]
    public void A_file_that_is_no_clear_table_is_refused(string text, string code) => Assert.Contains(code, Read(text).Problems.Select(p => p.Code));

    [Fact]
    public void Other_formats_and_encodings_are_named()
    {
        string Code(byte[] bytes) => Assert.Single(StockImportFile.Read(bytes, Today, true).Problems).Code;
        Assert.Equal(ImportCodes.IsExcel, Code([0x50, 0x4B, 3, 4, 1, 2]));
        Assert.Equal(ImportCodes.IsExcel, Code([0xD0, 0xCF, 0x11, 0xE0, 1]));
        Assert.Equal(ImportCodes.NotUtf8, Code([.. Encoding.ASCII.GetBytes($"{Head},remarks\nRING,22K,5,caf"), 0xE9])); // é in Windows-1252
        Assert.Equal(ImportCodes.NotUtf8, Code([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Head)]));
        Assert.Equal(ImportCodes.NotUtf8, Code(Encoding.Unicode.GetBytes(Head)));
    }

    [Fact]
    public void Size_and_rows_have_a_limit()
    {
        Assert.Equal(ImportCodes.TooBig, Assert.Single(StockImportFile.Read(new byte[StockImportFile.MaxBytes + 1], Today, true).Problems).Code);
        string Rows(int n) => Head + "\n" + string.Concat(Enumerable.Repeat("RING,22K,5\n", n));
        Assert.Equal(StockImportFile.MaxRows, Read(Rows(StockImportFile.MaxRows)).Rows.Count);
        Assert.Equal(ImportCodes.TooManyRows, Assert.Single(Read(Rows(StockImportFile.MaxRows + 1)).Problems).Code);
    }

    [Fact]
    public void Cost_needs_its_right() => Assert.Equal([(1, "cost", ImportCodes.CostNotAllowed)], Problems(Read($"{Head},cost\nRING,22K,5,100", cost: false)));

    // ---- cells ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1,234", ImportCodes.NumberComma)]
    [InlineData("1,234.5", ImportCodes.NumberComma)]
    [InlineData("1.00E+05", ImportCodes.ExcelChanged)]
    [InlineData("-5", ImportCodes.NumberInvalid)]
    [InlineData("5 g", ImportCodes.NumberInvalid)]
    [InlineData("1.234.5", ImportCodes.NumberInvalid)]
    [InlineData("૫", ImportCodes.NumberInvalid)]
    public void An_unclear_number_is_refused(string value, string code) => Assert.Equal(code, Refused("stone_wt", value));

    [Theory]
    [InlineData("12/25/2025", ImportCodes.DateMonthFirst)]
    [InlineData("31/02/2025", ImportCodes.DateInvalid)]
    [InlineData("5/6/25", ImportCodes.DateInvalid)]
    [InlineData("5.6.2025", ImportCodes.DateInvalid)]
    [InlineData("5/6-2025", ImportCodes.DateInvalid)]
    [InlineData("45000", ImportCodes.DateInvalid)]
    [InlineData("26/12/2026", ImportCodes.DateFuture)]
    public void An_unclear_date_is_refused(string value, string code) => Assert.Equal(code, Refused("received_on", value));

    [Theory]
    [InlineData("5/6/2025", 5, 6)]
    [InlineData("05-06-2025", 5, 6)]
    [InlineData("2025-06-05", 5, 6)]
    public void Days_come_first(string value, int day, int month) =>
        Assert.Equal(new DateOnly(2025, month, day), One($"{Head},received_on", $"RING,22K,5,{value}").ReceivedOn);

    [Theory]
    [InlineData("huid", "1.00E+05", ImportCodes.ExcelChanged)]
    [InlineData("huid", "1E+05", ImportCodes.ExcelChanged)]
    [InlineData("tag_no", "1.2E+11", ImportCodes.ExcelChanged)]
    [InlineData("tag_no", "01-Feb", ImportCodes.ExcelChanged)]
    [InlineData("tag_no", "Feb-12", ImportCodes.ExcelChanged)]
    [InlineData("tag_no", "R 12", ImportCodes.TagNoInvalid)]
    [InlineData("tag_no", "વીંટી1", ImportCodes.TagNoInvalid)]
    [InlineData("tag_no", "-12", ImportCodes.TagNoInvalid)]
    [InlineData("tag_no", "A12345678901234567890", ImportCodes.TagNoInvalid)]
    [InlineData("tag_no", "TEST", ImportCodes.TagNoTest)]
    [InlineData("tag_no", "test", ImportCodes.TagNoTest)]
    [InlineData("tag_no", "RG1234567890123", ImportCodes.TagNoTooLarge)]
    [InlineData("making_type", "PERGRAM", ImportCodes.MakingUnknown)]
    [InlineData("stone1_unit", "RATTI", ImportCodes.UnitUnknown)]
    [InlineData("stone1_pieces", "1.5", ImportCodes.NumberInvalid)]
    public void Other_cells_are_refused_with_their_own_text(string column, string value, string code) => Assert.Equal(code, Refused(column, value));

    [Fact]
    public void Small_letters_become_capitals_and_several_huids_share_a_cell()
    {
        var row = One($"{Head},tag_no,huid,making_type", "RING,22K,5,rg-1/a,ab12cd  ef34gh,per_gram");
        Assert.Equal("TEST1", One($"{Head},tag_no", "RING,22K,5,test1").TagNo); // only TEST itself is the printer's
        Assert.Equal(("RG-1/A", "PER_GRAM"), (row.TagNo, row.MakingType));
        Assert.Equal(["AB12CD", "EF34GH"], row.Huids);
    }

    [Fact]
    public void Every_problem_of_every_row_is_found_at_once()
    {
        var file = Read($"{Head},received_on,huid\nRING,22K,\"1,5\",1/13/2025,1E+05\nRING,22K,5\nRING,22K,abc,,\n");
        Assert.Equal([(2, "gross_wt", ImportCodes.NumberComma), (2, "huid", ImportCodes.ExcelChanged), (2, "received_on", ImportCodes.DateMonthFirst),
            (4, "gross_wt", ImportCodes.NumberInvalid)], Problems(file).OrderBy(p => p.Item1).ThenBy(p => p.Item2, StringComparer.Ordinal).ToList());
    }

    [Theory]
    [InlineData("1042,42,17,RG00001,", 3, "42")]  // only digits, no zero in front: maybe lost
    [InlineData("1042,00042,17", 0, null)]        // one zero in front: they survived
    [InlineData("RG00001,R-42,", 0, null)]        // no number with digits only
    public void Zeros_that_a_spreadsheet_may_have_taken_are_noticed(string tagNos, int count, string? example)
    {
        var file = Read("tag_no,category,purity,gross_wt\n" + string.Concat(tagNos.Split(',').Select(n => $"{n},RING,22K,5\n")));
        Assert.Empty(file.Problems);
        Assert.Equal(count == 0 ? null : (count, example!), file.ZerosMayBeLost());
    }

    // ---- the same file, and our own numbers ------------------------------------------------------------------------------

    [Fact]
    public void The_same_rows_have_the_same_hash_whatever_the_file_looks_like()
    {
        var hash = Read($"{Head},tag_no\nRING,22K,5,A1\nRING,22K,6,A2").ContentHash();
        Assert.Equal(hash, Read("\uFEFFtag_no;gross_wt;purity;category;net_wt\r\na2;6.000;22k;ring;6\r\n\r\nA1;5.0;22K;RING;\r\n").ContentHash());
        Assert.NotEqual(hash, Read($"{Head},tag_no\nRING,22K,5,A1\nRING,22K,6.001,A2").ContentHash());
        Assert.NotEqual(hash, Read($"{Head},tag_no\nRING,22K,5,A1").ContentHash());
    }

    [Theory]
    [InlineData("RG00042", "RG", 42)]
    [InlineData("RG100000", "RG", 100_000)]
    [InlineData("ABCDEF00001", "ABCDEF", 1)]
    [InlineData("RG0100000", null, 0)] // our counter writes RG100000
    [InlineData("RG0042", null, 0)]
    [InlineData("RG00000", null, 0)]
    [InlineData("RG-00042", null, 0)]
    [InlineData("00042", null, 0)]
    [InlineData("ABCDEFG00001", null, 0)] // no prefix has 7 letters
    [InlineData("R1G00042", null, 0)]
    public void Only_a_number_our_counter_could_make_moves_it(string tagNo, string? prefix, long no)
    {
        var shape = TagNumbers.OwnShape(tagNo);
        Assert.Equal(prefix, shape?.Prefix);
        if (shape is { } s) Assert.Equal(no, s.No);
    }
}
