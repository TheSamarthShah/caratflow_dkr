using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Inventory.Import;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;
using Xunit.Abstractions;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Stock import (D25, migration 125) through its endpoints, with the API running as <c>caratflow_app</c> (D17). Each test has
/// its own branch, category (with its own number prefix), purity and stone type.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class StockImportTests(PostgresFixture db, ITestOutputHelper output) : InvoiceTestBase(db), IAsyncLifetime
{
    private const string Url = "/api/stock/import";
    private const string Head = "tag_no,category,purity,gross_wt,making_type,making_value,huid,remarks";
    private string _owner = "", _cat = "", _pur = "", _stone = "", _series = "";
    private long _ring;

    // InvoiceTestBase makes the branch and purity first; this adds what an import names by code.
    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _owner = await SignInAsync(RoleLogins.Owner, _branch);
        _series = "I" + new string(Enumerable.Range(0, 5).Select(_ => (char)('A' + Random.Shared.Next(26))).ToArray());
        _cat = $"IR{_suffix}";
        _stone = $"DS{_suffix}";
        await using var conn = Db.OpenClient(Client);
        _ring = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix, default_making_type, default_making_value)
            VALUES (@_cat, @Name, 'GOLD', @_series, 'PER_GRAM', 450) RETURNING id
            """, new { _cat, _series, Name = $"Import ring {_suffix}" });
        _pur = (await conn.ExecuteScalarAsync<string>("SELECT code FROM core.metal_purities WHERE id = @_purity", new { _purity }))!;
    }

    // ---- check -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_check_names_every_problem_at_once_and_writes_nothing()
    {
        await TypedAsync(huid: "CHK001");
        var before = await SnapshotAsync();
        var check = await CheckAsync($"""
            {Head},supplier,net_wt,stone1_type,stone1_pieces,stone1_weight,stone1_unit
            ,NOSUCH,NOPUR,5,FIXED,100,,,NOSUP
            {_series}00001,{_cat},{_pur},5,FIXED,100,,
            A1,{_cat},{_pur},5,FIXED,100,DUP001,
            a1,{_cat},{_pur},5,FIXED,100,DUP001,
            ,{_cat},{_pur},5.0001,FIXED,100,CHK001,
            ,{_cat},{_pur},5,FIXED,100,XX,,,4.999
            ,{_cat},{_pur},0,FIXED,100,,
            ,{_cat},{_pur},5,PERCENT,,,????
            ,{_cat},{_pur},5,FIXED,100,,,,,NOSTONE,1,0.1,CT
            ,{_cat},{_pur},5,FIXED,100,,,,,{_stone},1,0.1,
            """);
        var problems = Problems(check);
        (int, string, string)[] expected =
        [
            (2, "category", ImportCodes.CategoryUnknown), (2, "purity", ImportCodes.PurityUnknown), (2, "supplier", ImportCodes.SupplierUnknown),
            (3, "tag_no", ImportCodes.TagNoUsed), (4, "tag_no", ImportCodes.Twice), (4, "huid", ImportCodes.Twice), (5, "tag_no", ImportCodes.Twice), (5, "huid", ImportCodes.Twice),
            (6, "gross_wt", MessageCodes.TooManyDecimals), (6, "huid", MessageCodes.HuidDuplicate), (7, "huid", MessageCodes.HuidInvalid), (7, "net_wt", ImportCodes.WeightDiffers),
            (9, "remarks", ImportCodes.LettersLost), (10, "stone1_type", ImportCodes.StoneTypeUnknown),
        ];
        foreach (var e in expected) Assert.Contains(e, problems);
        Assert.Contains(problems, p => p.Row == 8 && p.Column == "gross_wt");
        Assert.Contains(problems, p => p.Row == 9 && p.Column == "making_value");
        Assert.Contains(problems, p => p.Row == 11 && p.Column == "stone1_unit");
        Assert.Equal(expected.Length + 3, problems.Count);
        Assert.Null(check["fingerprint"]);
        Assert.Equal((10, 10, problems.Count), ((int)check["rows"]!, (int)check["badRows"]!, (int)check["problemCount"]!));
        // Each has a readable text, and names what stands in the file.
        Assert.All(check["problems"]!.AsArray(), p => Assert.True((string)p!["text"]! != (string)p["code"]! && !((string)p["text"]!).Contains("{{"), p.ToJsonString()));
        Assert.Contains("NOSUCH", Text(check, 2, "category"));
        Assert.Contains("5.000", Text(check, 7, "net_wt").Replace("5 ", "5.000 "));
        Assert.Contains("row 5", Text(check, 4, "tag_no"));
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task The_printers_test_code_is_refused_with_its_own_text()
    {
        var check = await CheckAsync($"{Head}\ntest,{_cat},{_pur},5,FIXED,100,,");
        Assert.Equal([(2, "tag_no", ImportCodes.TagNoTest)], Problems(check));
        Assert.StartsWith("TEST is the code on the printer's test label", Text(check, 2, "tag_no"));
        Assert.Null(check["fingerprint"]);
    }

    [Fact]
    public async Task Lost_zeros_are_a_warning_and_no_problem()
    {
        string File(params string[] tagNos) => Head + string.Concat(tagNos.Select(n => $"\n{n},{_cat},{_pur},5,FIXED,100,,"));
        var check = await CheckAsync(File("98765432101", "9876543210", $"X{_suffix}"));
        var warning = check["warnings"]!.AsArray().Single(w => (string)w!["code"]! == ImportCodes.WarnZerosLost)!;
        Assert.Equal("Tag numbers with digits only: 2, for example 9876543210. If your labels have zeros in front, they were lost in the spreadsheet.", (string)warning["text"]!);
        Assert.NotNull(check["fingerprint"]);
        Assert.DoesNotContain(ImportCodes.WarnZerosLost, Codes(await CheckAsync(File("98765432101", "09876543210"))));
        Assert.DoesNotContain(ImportCodes.WarnZerosLost, Codes(await CheckAsync(File($"X{_suffix}", ""))));
    }

    [Fact]
    public async Task Masters_are_found_by_code_or_by_a_name_that_only_one_has()
    {
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("""
            INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix) VALUES (@A, @Twin, 'GOLD', 'TWA'), (@B, @Twin, 'GOLD', 'TWB');
            INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix, is_active) VALUES (@C, @C, 'GOLD', 'TWC', FALSE)
            """, new { A = $"TA{_suffix}", B = $"TB{_suffix}", C = $"TC{_suffix}", Twin = $"Twin {_suffix}" });
        var check = await CheckAsync($"""
            category,purity,gross_wt
            import RING {_suffix},{_pur.ToLowerInvariant()},5
            {_cat.ToLowerInvariant()},{_pur},5
            Twin {_suffix},{_pur},5
            TC{_suffix},{_pur},5
            """);
        Assert.Equal([(4, "category", ImportCodes.CategoryAmbiguous), (5, "category", ImportCodes.CategoryUnknown)], Problems(check));
        // Nobody made a category.
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM inventory.item_category WHERE name LIKE 'import RING%'"));
    }

    [Fact]
    public async Task Warnings_do_not_stop_an_import()
    {
        await TypedAsync(); // 5 g, no HUID
        var check = await CheckAsync($"category,purity,gross_wt,stone1_type,stone1_pieces,stone1_weight,stone1_unit\n{_cat},{_pur},5\n{_cat},{_pur},6,{_stone},1,0.5,G");
        Assert.NotNull(check["fingerprint"]);
        Assert.Equal([ImportCodes.WarnLookalike, ImportCodes.WarnNoHuid, ImportCodes.WarnNoPrice, ImportCodes.WarnMakingDefault, ImportCodes.WarnNoDate],
            check["warnings"]!.AsArray().Select(w => (string)w!["code"]!));
        Assert.EndsWith("weights): 1. Were they entered before?", (string)check["warnings"]![0]!["text"]!); // the 6 g row does not look alike
    }

    // ---- the same rules as the tag screen ------------------------------------------------------------------------------------

    [Fact]
    public async Task An_imported_piece_is_stored_exactly_like_a_typed_one()
    {
        await using var conn = Db.OpenClient(Client);
        var supplier = await conn.ExecuteScalarAsync<long>("INSERT INTO core.parties (party_code, name, is_supplier) VALUES (@C, 'Maker', TRUE) RETURNING id", new { C = $"SU{_suffix}" });
        var stoneType = await conn.ExecuteScalarAsync<long>("SELECT id FROM inventory.stone_type WHERE code = @_stone", new { _stone });
        const string remarks = "જૂની વીંટી, \"nice\"";
        var typed = (long)(await DataAsync(await _http.SendJsonAsync("/api/stock/tags/save", new
        {
            header = new { categoryId = _ring, purityId = _purity, grossWt = 10.123m, makingType = "PERCENT", makingValue = 12.5m, supplierId = supplier, costAmount = 55000.5m, receivedOn = "2024-04-03", remarks },
            stones = new { add = new object[] { new { stoneTypeId = stoneType, pieces = 12, weight = 0.013m, weightUnit = "CT", rate = 45000m }, new { stoneTypeId = stoneType, pieces = 1, weight = 0.25m, weightUnit = "G", amount = 300m } } },
            huids = new { add = new[] { new { huid = "TYP001" }, new { huid = "TYP002" } } },
        }, _owner)))["tag"]!["id"]!;

        var csv = $"category,purity,gross_wt,making_type,making_value,supplier,cost,received_on,remarks,huid,"
            + "stone1_type,stone1_pieces,stone1_weight,stone1_unit,stone1_rate,stone1_amount,stone3_type,stone3_pieces,stone3_weight,stone3_unit,stone3_rate,stone3_amount\n"
            + $"{_cat},{_pur},10.123,percent,12.5,su{_suffix.ToLowerInvariant()},55000.50,3/4/2024,\"જૂની વીંટી, \"\"nice\"\"\",imp001 IMP002,{_stone},12,0.013,ct,45000,,{_stone},1,0.25,G,,300";
        var result = await ImportOkAsync(csv);
        var imported = await conn.ExecuteScalarAsync<long>("SELECT tag_id FROM inventory.stock_movement WHERE ref_doc_type = 'stock.import' AND ref_doc_id = @Id", new { Id = (long)result["id"]! });

        // Every column, also ones added later, except what must differ.
        async Task<string> Stored(long tag) => (await conn.ExecuteScalarAsync<string>("""
            SELECT jsonb_build_object(
                'tag', to_jsonb(t) - '{id,tag_no,created_at,updated_at}'::text[],
                'stones', (SELECT jsonb_agg(to_jsonb(s) - '{id,tag_id,created_at,updated_at}'::text[] ORDER BY s.line_no) FROM inventory.tag_stone s WHERE s.tag_id = t.id),
                'huids', (SELECT jsonb_agg(to_jsonb(h) - '{id,tag_id,huid,created_at,updated_at}'::text[]) FROM inventory.tag_huid h WHERE h.tag_id = t.id),
                'moves', (SELECT jsonb_agg(to_jsonb(m) - '{id,tag_id,created_at,ref_doc_type,ref_doc_id}'::text[]) FROM inventory.stock_movement m WHERE m.tag_id = t.id))::text
            FROM inventory.tag t WHERE t.id = @tag
            """, new { tag }))!;
        Assert.Equal(await Stored(typed), await Stored(imported));
        Assert.Contains("જૂની વીંટી", await Stored(imported));
        Assert.Equal(["IMP001", "IMP002"], await conn.QueryAsync<string>("SELECT huid FROM inventory.tag_huid WHERE tag_id = @imported ORDER BY huid", new { imported }));
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM inventory.stock_movement WHERE tag_id = @imported", new { imported }));
        // The change history knows it like any other tag (D15).
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM audit.row_change WHERE table_name = 'inventory.tag' AND operation = 'INSERT' AND row_key = @Id::text)", new { Id = imported }));
    }

    /// <summary>Labels (D26) of old numbers: any shape, up to the longest, and in the order a jammed roll is continued in.</summary>
    [Fact]
    public async Task An_imported_piece_prints_a_label_with_its_old_number()
    {
        const string labels = "/api/stock/labels";
        var longest = $"OLD-{_suffix}/12.345678901"[..20];
        string[] numbers = [longest, $"9{_suffix}", $"10{_suffix}", $"A.7/{_suffix}", $"A-7-{_suffix}"];
        await ImportOkAsync(Head + string.Concat(numbers.Select((n, i) => $"\n{n.ToLowerInvariant()},{_cat},{_pur},{i + 5}.125,FIXED,100,LAB00{i},")) + $"\n,{_cat},{_pur},4.5,FIXED,100,,");

        async Task<JsonNode> Check(bool reprints, object filters) =>
            await DataAsync(await _http.SendJsonAsync($"{labels}/check", new { query = new { filters }, reprints }, _owner));
        var check = await Check(false, new { });
        Assert.Equal((6, 0), ((int)check["without"]!, (int)check["with"]!));
        var items = check["items"]!.DeepClone();
        var answer = await DataAsync(await _http.SendJsonAsync($"{labels}/print", new { items }, _owner));
        var printed = answer["labels"]!.AsArray().ToDictionary(l => (string)l!["tagNo"]!, l => l!);
        Assert.Equal(numbers.Append($"{_series}00001").Order(), printed.Keys.Order()); // the row without a number got ours
        for (var i = 0; i < numbers.Length; i++)
        {
            var label = printed[numbers[i]];
            Assert.Equal((i + 5.125m, i + 5.125m, 1), ((decimal)label["grossWt"]!, (decimal)label["netWt"]!, (int)label["copyNo"]!));
            Assert.Equal((_pur, $"LAB00{i}"), ((string)label["purityCode"]!, (string)label["huids"]!.AsArray().Single()!));
        }

        // The range from the third number on is exactly the rest of the roll, whatever the old numbers look like.
        var roll = printed.Keys.ToList();
        var rest = await Check(true, new { tagNo = new { op = "between", value = roll[2].ToLowerInvariant(), value2 = roll[^1] } });
        Assert.Equal(roll.Skip(2), rest["items"]!.AsArray().Select(i => printed.Single(l => (long)l.Value["tagId"]! == (long)i!["tagId"]!).Key));
    }

    [Fact]
    public async Task Without_making_the_category_decides_and_one_of_the_two_is_a_problem()
    {
        var check = await CheckAsync($"category,purity,gross_wt,making_type,making_value\n{_cat},{_pur},5,,\n{_cat},{_pur},5,FIXED,\n{_cat},{_pur},5,,100");
        Assert.Equal([3, 4], Problems(check).Select(p => p.Row));
        await ImportOkAsync($"category,purity,gross_wt\n{_cat},{_pur},5");
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(("PER_GRAM", 450m), await conn.QuerySingleAsync<(string, decimal)>("SELECT making_type, making_value FROM inventory.tag WHERE category_id = @_ring", new { _ring }));
    }

    [Fact]
    public async Task The_sums_of_the_check_are_those_of_the_stock_list_afterwards()
    {
        await using (var conn = Db.OpenClient(Client))
            await conn.ExecuteAsync("INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@C, 'Import 18K', 'GOLD', 75)", new { C = $"IX{_suffix}" });
        var csv = new StringBuilder("category,purity,gross_wt,stone1_type,stone1_pieces,stone1_weight,stone1_unit\n");
        for (var i = 1; i <= 60; i++) csv.Append(CultureInfo.InvariantCulture, $"{_cat},{(i % 3 == 0 ? $"IX{_suffix}" : _pur)},{i}.{i:D3},{_stone},{i},0.{i:D3},CT\n");
        var check = await CheckAsync(csv.ToString());
        var result = await ImportOkAsync(csv.ToString());
        var list = await DataAsync(await _http.SendJsonAsync("/api/stock/tags/list", new { page = new { index = 0, size = 100 } }, _owner));
        static List<(string, int, decimal, decimal, decimal)> Sums(JsonNode totals) => totals.AsArray()
            .Select(t => ((string)t!["purityCode"]!, (int)t["pieces"]!, (decimal)t["grossWt"]!, (decimal)t["netWt"]!, (decimal)t["fineWt"]!)).OrderBy(t => t.Item1, StringComparer.Ordinal).ToList();
        Assert.Equal(2, Sums(check["byPurity"]!).Count);
        Assert.Equal(Sums(check["byPurity"]!), Sums(result["byPurity"]!));
        Assert.Equal(Sums(check["byPurity"]!), Sums(list["byPurity"]!));
    }

    // ---- tag numbers ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Old_numbers_are_kept_and_our_own_go_on_after_them()
    {
        var csv = $"{Head}\n,{_cat},{_pur},1\n{_series.ToLowerInvariant()}00500,{_cat},{_pur},2\nR/123,{_cat},{_pur},3\n,{_cat},{_pur},4\n{_series}7,{_cat},{_pur},5".Replace("R/123", $"R/{_suffix}");
        var check = await CheckAsync(csv);
        Assert.Equal((_series, $"{_series}00501"), ((string)check["numbers"]![0]!["prefix"]!, (string)check["numbers"]![0]!["next"]!));
        Assert.DoesNotContain(ImportCodes.WarnJump, Codes(check)); // 500 is not far
        await ImportOkAsync(csv);
        await using var conn = Db.OpenClient(Client);
        Assert.Equal([$"{_series}00501", $"{_series}00500", $"R/{_suffix}", $"{_series}00502", $"{_series}7"],
            await conn.QueryAsync<string>("SELECT tag_no FROM inventory.tag WHERE category_id = @_ring ORDER BY gross_wt", new { _ring }));
        Assert.Equal($"{_series}00503", await TypedAsync());
        // Billing scans the number as the browser sends it; a slash arrives as %2F.
        var scanned = await DataAsync(await _http.SendJsonAsync($"/api/stock/tags/by-no/{Uri.EscapeDataString($"r/{_suffix.ToLowerInvariant()}")}", null, _token, HttpMethod.Get));
        Assert.Equal($"R/{_suffix}", (string)scanned["tagNo"]!);
    }

    [Fact]
    public async Task An_old_number_of_a_prefix_nobody_uses_yet_keeps_that_series_free_too()
    {
        var other = "J" + _series[1..];
        await ImportOkAsync($"{Head}\n{other}00009,{_cat},{_pur},1");
        await using (var conn = Db.OpenClient(Client))
            await conn.ExecuteAsync("UPDATE inventory.item_category SET tag_prefix = @other WHERE id = @_ring", new { other, _ring });
        Assert.Equal($"{other}00010", await TypedAsync());
    }

    [Fact]
    public async Task A_far_jump_of_the_counter_is_shown_with_its_row_and_number()
    {
        // 900, 1800, 2700: together far, but each alone near. Then a typing mistake, and one of the same prefix behind it.
        var check = await CheckAsync($"{Head}\n{_series}90001,{_cat},{_pur},1\n{_series}01800,{_cat},{_pur},1\n{_series}00900,{_cat},{_pur},1\n{_series}02700,{_cat},{_pur},1\n{_series}90002,{_cat},{_pur},1");
        var jump = Assert.Single(check["warnings"]!.AsArray(), w => (string)w!["code"]! == ImportCodes.WarnJump)!;
        Assert.True((bool)jump["important"]!);
        foreach (var part in new[] { "Row 2", $"{_series}90001", "2700", $"{_series}90002" }) Assert.Contains(part, (string)jump["text"]!);
        Assert.NotNull(check["fingerprint"]); // a warning: the shop may really be there
        Assert.Equal(ImportCodes.WarnJump, Codes(await CheckAsync($"{Head}\n{_series}01001,{_cat},{_pur},1"))[0]);
        Assert.DoesNotContain(ImportCodes.WarnJump, Codes(await CheckAsync($"{Head}\n{_series}01000,{_cat},{_pur},1")));
    }

    // ---- safe to repeat ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_same_rows_are_imported_once_whatever_the_file_is_called()
    {
        var first = await ImportOkAsync($"category,purity,gross_wt\n{_cat},{_pur},5\n{_cat},{_pur},6");
        var again = $"purity;gross_wt;category\r\n{_pur};6.0;{_cat}\r\n{_pur};5.000;{_cat}\r\n"; // sorted and saved by another program
        var problem = Assert.Single((await CheckAsync(again))["problems"]!.AsArray())!;
        Assert.Equal(MessageCodes.StockImportAlready, (string)problem["code"]!);
        Assert.Contains($"import {(long)first["id"]!}", (string)problem["text"]!);
        await RefusedAsync(await ImportAsync(again, new string('0', 64)), MessageCodes.StockImportAlready);

        var other = await NewBranchAsync($"IB{_suffix}", "24");
        var there = await SignInAsync(RoleLogins.Owner, other);
        Assert.Equal(MessageCodes.StockImportAlreadyElsewhere, (string)(await CheckAsync(again, there))["problems"]![0]!["code"]!);
        await RefusedAsync(await ImportAsync(again, "x", token: there), MessageCodes.StockImportAlreadyElsewhere);
        Assert.Equal(2, await PiecesOfRingAsync());
    }

    [Fact]
    public async Task A_lost_answer_is_asked_again_with_the_same_key()
    {
        var csv = $"category,purity,gross_wt\n{_cat},{_pur},5";
        var (print, key) = (await PrintAsync(csv), Guid.NewGuid());
        var first = await DataAsync(await ImportAsync(csv, print, key));
        var second = await DataAsync(await ImportAsync(csv, print, key));
        Assert.Equal((false, true, (long)first["id"]!), ((bool)first["alreadyDone"]!, (bool)second["alreadyDone"]!, (long)second["id"]!));
        Assert.Equal(first["byPurity"]!.ToJsonString(), second["byPurity"]!.ToJsonString());
        await RefusedAsync(await ImportAsync($"{csv}1", print, key), MessageCodes.StockImportCheckAgain); // the key with another file
        Assert.Equal(1, await PiecesOfRingAsync());
    }

    [Fact]
    public async Task Two_people_at_once_import_one_file_once()
    {
        var csv = $"category,purity,gross_wt\n{_cat},{_pur},5";
        var print = await PrintAsync(csv);
        var (key, other) = (Guid.NewGuid(), Guid.NewGuid());
        // Twice with the same key (a double click) and once with another one (a second person).
        var answers = await Task.WhenAll(ImportAsync(csv, print, key), ImportAsync(csv, print, key), ImportAsync(csv, print, other));
        Assert.All(answers, a => Assert.True(a.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict));
        Assert.Contains(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1, await PiecesOfRingAsync());

        // Two different files with one old number in common: one wins, the other must check again.
        string File(int gross) => $"{Head}\nZ-{_suffix},{_cat},{_pur},{gross}";
        var (a, b) = (await PrintAsync(File(7)), await PrintAsync(File(8)));
        var both = await Task.WhenAll(ImportAsync(File(7), a), ImportAsync(File(8), b));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], both.Select(r => r.StatusCode).Order());
        await RefusedAsync(both.Single(r => r.StatusCode == HttpStatusCode.Conflict), MessageCodes.StockImportCheckAgain);
    }

    // ---- exactly what was checked ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task What_changed_since_the_check_stops_the_import()
    {
        await using var conn = Db.OpenClient(Client);
        async Task Refused(string csv, Func<Task> change)
        {
            var print = await PrintAsync(csv);
            await change();
            await RefusedAsync(await ImportAsync(csv, print), MessageCodes.StockImportCheckAgain);
        }
        var plain = $"category,purity,gross_wt\n{_cat},{_pur},5";
        await Refused(plain, () => conn.ExecuteAsync("UPDATE inventory.item_category SET default_making_value = 500 WHERE id = @_ring", new { _ring }));
        await Refused(plain, () => conn.ExecuteAsync("UPDATE core.metal_purities SET touch_percent = 91.7 WHERE id = @_purity", new { _purity }));
        await Refused(plain, () => conn.ExecuteAsync("UPDATE inventory.item_category SET is_active = FALSE WHERE id = @_ring", new { _ring }));
        await conn.ExecuteAsync("UPDATE inventory.item_category SET is_active = TRUE WHERE id = @_ring", new { _ring });
        await Refused($"{Head}\n{_series}00001,{_cat},{_pur},5", () => TypedAsync()); // a counter took number 1
        await Refused($"category,purity,gross_wt,huid\n{_cat},{_pur},5,LAT001", () => TypedAsync(huid: "LAT001"));
        await RefusedAsync(await ImportAsync(plain, null), MessageCodes.StockImportCheckAgain); // never checked
        await RefusedAsync(await ImportAsync($"{plain}\n{_cat},{_pur},x", await PrintAsync(plain)), MessageCodes.StockImportCheckAgain); // another file
        Assert.Equal(2, await PiecesOfRingAsync()); // the two typed ones

        // Our own number for a row without one is no part of what was checked: a tag saved meanwhile changes nothing.
        var print = await PrintAsync(plain);
        await TypedAsync();
        await DataAsync(await ImportAsync(plain, print));
    }

    [Fact]
    public async Task A_huid_saved_at_the_very_same_moment_stops_the_import()
    {
        var csv = $"category,purity,gross_wt,huid\n{_cat},{_pur},5,RAC001";
        var print = await PrintAsync(csv);
        await using var conn = Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx);
        await conn.ExecuteAsync("""
            WITH t AS (INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt, fine_wt, making_type, making_value, received_on)
                       VALUES (@No, @_branch, @_ring, @_purity, 91.6, 5, 0, 5, 4.58, 'FIXED', 1, CURRENT_DATE) RETURNING id)
            INSERT INTO inventory.stock_movement (tag_id, movement_type, to_branch_id, gross_wt, net_wt, fine_wt) SELECT id, 'ENTRY', @_branch, 5, 5, 4.58 FROM t;
            INSERT INTO inventory.tag_huid (tag_id, huid) SELECT id, 'RAC001' FROM inventory.tag WHERE tag_no = @No
            """, new { No = $"RACE{_suffix}", _branch, _ring, _purity }, tx);
        var import = ImportAsync(csv, print); // does not see the open transaction, then waits at the unique index
        await WaitForLockAsync(import);
        await tx.CommitAsync();
        await RefusedAsync(await import, MessageCodes.StockImportCheckAgain);
        Assert.Contains((2, "huid", MessageCodes.HuidDuplicate), Problems(await CheckAsync(csv)));
    }

    // ---- an open stock count (D20) -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_open_stock_count_refuses_the_import_and_is_named()
    {
        var csv = $"category,purity,gross_wt\n{_cat},{_pur},5";
        var print = await PrintAsync(csv);
        var count = await StartCountAsync();
        var refused = await RefusedAsync(await ImportAsync(csv, print), MessageCodes.StockImportCountOpen);
        Assert.Contains($"Stock count {count} ", refused.Text);
        var check = await CheckAsync(csv);
        Assert.Null(check["fingerprint"]);
        Assert.Equal((MessageCodes.StockImportCountOpen, refused.Text), ((string)check["problems"]![0]!["code"]!, (string)check["problems"]![0]!["text"]!));
        Assert.Equal(1, (int)check["byPurity"]![0]!["pieces"]!); // the rest of the check is still there

        var other = await SignInAsync(RoleLogins.Owner, await NewBranchAsync($"IC{_suffix}", "24"));
        Assert.NotNull((await CheckAsync(csv, other))["fingerprint"]); // another branch's count is none of its business
        await DataAsync(await _http.SendJsonAsync($"/api/stock/counts/{count}/close", new { }, _owner));
        await DataAsync(await ImportAsync(csv, print));
    }

    [Fact]
    public async Task A_count_started_during_the_import_still_comes_out_right()
    {
        var there = await TypedAsync(); // in stock before
        var csv = $"{Head}\n{_series}00700,{_cat},{_pur},5\nQ-{_suffix},{_cat},{_pur},6";
        var print = await PrintAsync(csv);
        Task<HttpResponseMessage> import;
        long count;
        await using (var conn = Db.OpenClient(Client))
        {
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await conn.ExecuteAsync("SELECT 1 FROM inventory.tag_number_series WHERE prefix = @_series FOR UPDATE", new { _series }, tx);
            import = ImportAsync(csv, print); // past its look for an open count, waiting for the number series
            await WaitForLockAsync(import);
            count = await StartCountAsync(); // does not wait for the import
            await tx.RollbackAsync();
        }
        await DataAsync(await import);
        await DataAsync(await _http.SendJsonAsync($"/api/stock/counts/{count}/scans", new { scanKey = Guid.NewGuid(), code = $"q-{_suffix}" }, _token));
        await DataAsync(await _http.SendJsonAsync($"/api/stock/counts/{count}/close", new { }, _owner));
        var rows = (await DataAsync(await _http.SendJsonAsync($"/api/stock/counts/{count}/pieces", new { page = new { index = 0, size = 100 } }, _owner))).AsArray()
            .Select(r => ((string)r!["code"]!, (string)r["outcome"]!, (string?)r["why"])).ToHashSet();
        Assert.Contains((there, "MISSING", null), rows);                       // it was there at the start and nobody scanned it
        Assert.Contains(($"{_series}00700", "TO_CHECK", "ENTRY"), rows);       // came during the count, never "missing"
        Assert.Contains(($"Q-{_suffix}", "FOUND", null), rows);
    }

    // ---- past imports ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Past_imports_show_who_when_and_which_pieces_in_their_branch_only()
    {
        var csv = $"{Head}\nP1-{_suffix},{_cat},{_pur},5\nP2-{_suffix},{_cat},{_pur},6\nP3-{_suffix},{_cat},{_pur},7";
        var id = (long)(await DataAsync(await ImportAsync(csv, await PrintAsync(csv), name: "જૂનો સ્ટોક.csv")))["id"]!;
        var item = Assert.Single((await DataAsync(await _http.SendJsonAsync($"{Url}/list", new { }, _owner))).AsArray())!;
        Assert.Equal((id, "જૂનો સ્ટોક.csv", 3), ((long)item["id"]!, (string)item["fileName"]!, (int)item["pieces"]!));
        Assert.NotEmpty((string)item["createdBy"]!);

        var other = await NewBranchAsync($"IP{_suffix}", "24");
        await using var conn = Db.OpenClient(Client);
        var (one, two) = (await conn.ExecuteScalarAsync<long>("SELECT id FROM inventory.tag WHERE tag_no = @N", new { N = $"P1-{_suffix}" }),
            await conn.ExecuteScalarAsync<long>("SELECT id FROM inventory.tag WHERE tag_no = @N", new { N = $"P2-{_suffix}" }));
        await DataAsync(await _http.SendJsonAsync($"/api/stock/tags/{one}/transfer", new { rowVersion = 1, toBranchId = other }, _owner));
        await DataAsync(await _http.SendJsonAsync($"/api/stock/tags/{two}/remove", new { rowVersion = 1, reason = "Wrong" }, _owner));
        var pieces = (await DataAsync(await _http.SendJsonAsync($"{Url}/{id}/pieces", new { }, _owner))).AsArray()
            .Select(p => ((string)p!["tagNo"]!, (string)p["status"]!, p["tagId"] is null, (decimal)p["grossWt"]!)).ToList();
        Assert.Equal([($"P1-{_suffix}", "OTHER_BRANCH", true, 5m), ($"P2-{_suffix}", "REMOVED", false, 6m), ($"P3-{_suffix}", "IN_STOCK", false, 7m)], pieces);

        var there = await SignInAsync(RoleLogins.Owner, other);
        Assert.Empty((await DataAsync(await _http.SendJsonAsync($"{Url}/list", new { }, there))).AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await _http.SendJsonAsync($"{Url}/{id}/pieces", new { }, there)).StatusCode);
        // The pieces went into the branch of the sign-in, and a removed number is never given again.
        Assert.Contains((2, "tag_no", ImportCodes.TagNoUsed), Problems(await CheckAsync($"{Head}\nP2-{_suffix},{_cat},{_pur},5", there)));
    }

    [Fact]
    public async Task The_page_gets_the_columns_and_the_active_codes()
    {
        var setup = await DataAsync(await _http.SendJsonAsync($"{Url}/setup", null, _owner, HttpMethod.Get));
        Assert.Equal(StockImportFile.Columns, setup["columns"]!.AsArray().Select(c => (string)c!));
        Assert.Contains(setup["categories"]!.AsArray(), c => (string)c!["code"]! == _cat);
        // The template (its header alone) is read by the same server.
        Assert.Equal(ImportCodes.Empty, (string)(await CheckAsync(string.Join(',', StockImportFile.Columns)))["problems"]![0]!["code"]!);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_an_answer_not_an_error()
    {
        var check = await CheckAsync(new string('x', StockImportFile.MaxBytes + 1));
        Assert.Equal(ImportCodes.TooBig, (string)check["problems"]![0]!["code"]!);
    }

    // ---- the database's own guards --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_import_is_append_only_and_must_match_its_movements()
    {
        var id = (long)(await ImportOkAsync($"category,purity,gross_wt\n{_cat},{_pur},5"))["id"]!;
        async Task Refuses(string state, string sql, bool owner = false)
        {
            await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await ActAsync(conn, tx);
            var error = await Assert.ThrowsAsync<PostgresException>(async () => { await conn.ExecuteAsync(sql, new { id, _branch }, tx); await tx.CommitAsync(); });
            Assert.True(error.SqlState == state, $"{sql}: {error.SqlState} {error.MessageText}");
        }
        foreach (var sql in new[] { "UPDATE inventory.stock_import SET pieces = 2 WHERE id = @id", "DELETE FROM inventory.stock_import WHERE id = @id" })
        {
            await Refuses("42501", sql);
            await Refuses("CFS11", sql, owner: true);
        }
        await Refuses("CFS11", "TRUNCATE inventory.stock_import", owner: true);
        await Refuses("CFS12", """
            INSERT INTO inventory.stock_import (import_key, branch_id, file_name, content_hash, pieces) VALUES (gen_random_uuid(), @_branch, 'x', repeat('a', 64), 1)
            """);
    }

    // ---- 5,000 pieces ---------------------------------------------------------------------------------------------------------------

    /// <summary>One bad row saves nothing; without it all are stored. Prints how long it takes and how long others wait (D25).</summary>
    [Fact]
    public async Task Five_thousand_pieces_all_or_none()
    {
        var csv = new StringBuilder($"{Head},stone1_type,stone1_pieces,stone1_weight,stone1_unit,stone1_rate\n");
        for (var i = 1; i <= 4_999; i++)
        {
            // From 5000 up: the tags typed during the import take 1, 2, 3 … and must not meet an old number.
            var no = i % 2 == 0 ? $"{_series}{5_000 + i:D5}" : i % 5 == 0 ? "" : $"L-{_suffix}-{i}";
            var stone = i % 3 == 0 ? $",{_stone},{1 + i % 9},0.{1 + i % 400:D3},CT,45000" : "";
            csv.Append(CultureInfo.InvariantCulture, $"{no},{_cat},{_pur},{5 + i % 20}.{i % 1000:D3},FIXED,{100 + i % 50},{Huid(i)},પીસ {i}{stone}\n");
        }
        var bad = csv + $",{_cat},{_pur},abc,FIXED,100,,\n";
        var good = csv + $",{_cat},{_pur},5,FIXED,100,,\n";

        var before = await SnapshotAsync();
        var check = await CheckAsync(bad);
        Assert.Equal([(5001, "gross_wt", ImportCodes.NumberInvalid)], Problems(check));
        Assert.Equal((1, 4_999), ((int)check["badRows"]!, (int)check["byPurity"]![0]!["pieces"]!));
        // Even with the good file's fingerprint the bad file stores nothing and takes no number.
        var watch = Stopwatch.StartNew();
        var print = await PrintAsync(good);
        var checkTime = watch.Elapsed;
        await RefusedAsync(await ImportAsync(bad, print), MessageCodes.StockImportCheckAgain);
        Assert.Equal(before, await SnapshotAsync());

        // Other counters work on meanwhile: tags of the same prefix wait for the number series, others and bills don't.
        var bill = Bill(await NewTagAsync(5m));
        watch.Restart();
        var import = ImportAsync(good, print);
        var same = LongestAsync(import, () => TypedAsync());
        var otherPrefix = LongestAsync(import, async () => await DataAsync(await SaveTagAsync(_category)));
        var pricing = LongestAsync(import, async () => await OkAsync("calculate", bill));
        var result = await DataAsync(await import);
        var importTime = watch.Elapsed;
        output.WriteLine($"5,000 pieces: check {checkTime.TotalSeconds:F1} s, import {importTime.TotalSeconds:F1} s (with three others working). "
            + $"Longest wait: tag of the same prefix {(await same).TotalSeconds:F1} s, tag of another prefix {(await otherPrefix).TotalSeconds:F2} s, pricing a bill {(await pricing).TotalSeconds:F2} s.");
        Assert.Equal(5_000, (int)result["pieces"]!);

        await using var conn = Db.OpenClient(Client);
        Assert.Equal((5_000, 5_000, 5_000), await conn.QuerySingleAsync<(int, int, int)>("""
            SELECT count(*)::int, count(DISTINCT m.tag_id)::int, count(*) FILTER (WHERE m.movement_type = 'ENTRY' AND m.from_branch_id IS NULL AND m.to_branch_id = @_branch)::int
            FROM inventory.stock_movement m WHERE m.ref_doc_type = 'stock.import' AND m.ref_doc_id = @Id
            """, new { _branch, Id = (long)result["id"]! }));
        Assert.True(checkTime < TimeSpan.FromSeconds(20) && importTime < TimeSpan.FromSeconds(50), $"{checkTime} {importTime}"); // NGINX gives up after 60 s
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------------------

    private static string Huid(int i)
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var huid = new char[6];
        for (var (at, n) = (5, i); at >= 1; at--, n /= 36) huid[at] = letters[n % 36];
        huid[0] = '9'; // no other test's HUID starts with 9
        return new string(huid);
    }

    /// <summary>Repeats <paramref name="work"/> until the import has ended; the longest single run.</summary>
    private static async Task<TimeSpan> LongestAsync(Task import, Func<Task> work)
    {
        var longest = TimeSpan.Zero;
        while (!import.IsCompleted)
        {
            var one = Stopwatch.StartNew();
            await work();
            if (one.Elapsed > longest) longest = one.Elapsed;
        }
        return longest;
    }

    private Task<HttpResponseMessage> SaveTagAsync(long category, string? huid = null) => _http.SendJsonAsync("/api/stock/tags/save", new
    {
        header = new { categoryId = category, purityId = _purity, grossWt = 5m, makingType = "FIXED", makingValue = 100m },
        huids = huid is null ? null : new { add = new[] { new { huid } } },
    }, _owner);

    /// <summary>A piece entered on the tag screen; its number.</summary>
    private async Task<string> TypedAsync(string? huid = null) => (string)(await DataAsync(await SaveTagAsync(_ring, huid)))["tag"]!["tagNo"]!;

    private Task<HttpResponseMessage> SendAsync(string path, string csv, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(csv)) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? _owner);
        return _http.SendAsync(request);
    }

    private async Task<JsonNode> CheckAsync(string csv, string? token = null) => await DataAsync(await SendAsync($"{Url}/check", csv, token));
    private async Task<string> PrintAsync(string csv)
    {
        var check = await CheckAsync(csv);
        Assert.True(check["fingerprint"] is not null, check["problems"]!.ToJsonString());
        return (string)check["fingerprint"]!;
    }

    private Task<HttpResponseMessage> ImportAsync(string csv, string? fingerprint, Guid? key = null, string name = "stock.csv", string? token = null) =>
        SendAsync($"{Url}?key={key ?? Guid.NewGuid()}&fingerprint={fingerprint}&fileName={Uri.EscapeDataString(name)}", csv, token);
    private async Task<JsonNode> ImportOkAsync(string csv) => await DataAsync(await ImportAsync(csv, await PrintAsync(csv)));

    private static List<(int Row, string Column, string Code)> Problems(JsonNode check) =>
        check["problems"]!.AsArray().Select(p => ((int?)p!["row"] ?? 0, (string?)p["column"] ?? "", (string)p["code"]!)).ToList();
    private static string Text(JsonNode check, int row, string column) =>
        (string)check["problems"]!.AsArray().Single(p => (int?)p!["row"] == row && (string?)p["column"] == column)!["text"]!;
    private static List<string> Codes(JsonNode check) => check["warnings"]!.AsArray().Select(w => (string)w!["code"]!).ToList();

    private static async Task<ApiMessage> RefusedAsync(HttpResponseMessage response, string code)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal(code, message.Code);
        Assert.True(message.Text != code && !message.Text.Contains("{{"), message.Text);
        return message;
    }

    private async Task<long> StartCountAsync() =>
        (long)(await DataAsync(await _http.SendJsonAsync("/api/stock/counts/start", new { }, _owner)))["head"]!["id"]!;

    private async Task<int> PiecesOfRingAsync()
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM inventory.tag WHERE category_id = @_ring", new { _ring });
    }

    /// <summary>Everything an import could touch.</summary>
    private async Task<string> SnapshotAsync()
    {
        await using var conn = Db.OpenClient(Client);
        return (await conn.ExecuteScalarAsync<string>("""
            SELECT concat_ws('|', (SELECT count(*) FROM inventory.tag), (SELECT count(*) FROM inventory.stock_movement), (SELECT count(*) FROM inventory.tag_huid),
                (SELECT count(*) FROM inventory.tag_stone), (SELECT count(*) FROM inventory.stock_import), (SELECT sum(last_no) FROM inventory.tag_number_series),
                (SELECT count(*) FROM inventory.item_category))
            """))!;
    }

    private Task ActAsync(NpgsqlConnection conn, NpgsqlTransaction tx) =>
        conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = Client.UserId }, tx);

    private async Task WaitForLockAsync(Task running)
    {
        await using var monitor = Db.OpenClient(Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await monitor.ExecuteScalarAsync<int>(
                   "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0)
        {
            Assert.False(running.IsCompleted, "It finished without waiting.");
            await Task.Delay(10, timeout.Token);
        }
    }
}
