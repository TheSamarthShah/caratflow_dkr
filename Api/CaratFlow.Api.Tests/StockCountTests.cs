using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Inventory.Counts;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Xunit.Abstractions;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Stock counts (D20, migration 119) through the endpoints, with the API running as <c>caratflow_app</c> (D17). Pieces are
/// entered, sold, voided, moved and removed through their own endpoints, so every movement is a real one.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class StockCountTests(PostgresFixture db, ITestOutputHelper output) : InvoiceTestBase(db)
{
    private const string Counts = "/api/stock/counts";
    private string? _managerToken;

    // ---- what is expected ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_case_of_the_table_comes_out_as_decided()
    {
        var other = await NewBranchAsync($"OB{_suffix}", "24");
        var elsewhere = await SignInAsync(RoleLogins.Manager, other);
        async Task<Piece> At(string token) => await PieceAsync(token: token);

        // Before the start.
        var (still, seen) = (await PieceAsync(), await PieceAsync());
        var (soldUnseen, seenThenSold, soldThenSeen, readBeforeSale) = (await PieceAsync(), await PieceAsync(), await PieceAsync(), await PieceAsync());
        var (oldSale, oldSaleSeen) = (await PieceAsync(), await PieceAsync());
        var (back, backSeen, backAfterScan) = (await PieceAsync(), await PieceAsync(), await PieceAsync());
        var (round, roundSeen) = (await PieceAsync(), await PieceAsync());
        var (arrives, arrivesSeen) = (await At(elsewhere), await At(elsewhere));
        var (leaves, seenThenLeaves, leavesThenSeen, outAndBack) = (await PieceAsync(), await PieceAsync(), await PieceAsync(), await PieceAsync());
        var (removed, seenThenRemoved, removedThenSeen) = (await PieceAsync(), await PieceAsync(), await PieceAsync());
        var (heavier, heavierSeen, correctedBefore) = (await PieceAsync(), await PieceAsync(), await PieceAsync());
        var foreign = await At(elsewhere);
        await SellAsync(oldSale);
        await SellAsync(oldSaleSeen);
        var bills = new Dictionary<Piece, JsonNode>();
        foreach (var p in new[] { back, backSeen, backAfterScan }) bills[p] = await SellAsync(p);
        await CorrectWeightAsync(correctedBefore, 6m); // an ADJUST before the start is no movement of the count

        var count = await StartAsync();

        // During the count.
        foreach (var p in new[] { seen, seenThenSold, seenThenLeaves, seenThenRemoved, heavierSeen }) Assert.Equal("FOUND", Answer(await ScanAsync(count, p.No)));
        await SellAsync(soldUnseen);
        await SellAsync(seenThenSold);
        var bill = await SellAsync(soldThenSeen);
        var soldAnswer = await ScanAsync(count, soldThenSeen.No);
        Assert.Equal(("SOLD", (string)bill["invoiceNo"]!), (Answer(soldAnswer), (string)soldAnswer["billNo"]!));
        await SellAsync(readBeforeSale);
        Assert.Equal("SOLD", Answer(await ScanAsync(count, readBeforeSale.No, waitedMs: 3_600_000))); // read offline, before the sale
        Assert.Equal("SOLD", Answer(await ScanAsync(count, oldSaleSeen.No)));
        // Answered "sold", then the bill is voided: found, with no second scan.
        Assert.Equal("SOLD", Answer(await ScanAsync(count, backAfterScan.No)));
        foreach (var p in new[] { back, backSeen, backAfterScan }) await VoidAsync(bills[p]);
        foreach (var p in new[] { round, roundSeen }) await VoidAsync(await SellAsync(p));
        var (added, addedSeen) = (await PieceAsync(), await PieceAsync());
        await MoveAsync(arrives, _branch, elsewhere);
        await MoveAsync(arrivesSeen, _branch, elsewhere);
        await MoveAsync(leaves, other);
        await MoveAsync(seenThenLeaves, other);
        await MoveAsync(leavesThenSeen, other);
        await MoveAsync(outAndBack, other);
        await MoveAsync(outAndBack, _branch, elsewhere);
        await RemoveAsync(removed);
        await RemoveAsync(seenThenRemoved);
        await RemoveAsync(removedThenSeen);
        await CorrectWeightAsync(heavier, 7m);
        await CorrectWeightAsync(heavierSeen, 7m);
        foreach (var p in new[] { backSeen, roundSeen, addedSeen, arrivesSeen }) Assert.Equal("FOUND", Answer(await ScanAsync(count, p.No)));
        Assert.Equal(("REMOVED", "Melted"), (Answer(await ScanAsync(count, removedThenSeen.No)), (string)(await ScanAsync(count, removedThenSeen.No))["removedReason"]!));
        foreach (var p in new[] { leavesThenSeen, foreign })
        {
            var answer = await ScanAsync(count, p.No);
            Assert.Equal("OTHER_BRANCH", Answer(answer));
            foreach (var hidden in new[] { "categoryName", "purityCode", "grossWt", "billNo", "removedReason" }) Assert.Null(answer[hidden]);
        }
        Assert.Equal("UNKNOWN", Answer(await ScanAsync(count, "no such tag")));

        // The live view says the same as the stored result.
        var live = await PiecesAsync(count);
        Assert.False((bool)(await EndAsync(count, "close"))["alreadyEnded"]!);
        var rows = await PiecesAsync(count);
        Assert.Equal(live.Keys.Order(), rows.Keys.Order());
        Assert.All(rows, r => Assert.Equal(Outcome(live[r.Key]), Outcome(r.Value)));

        var expected = new Dictionary<string, (string, string?, bool)>
        {
            [still.No] = ("MISSING", null, false),
            [soldUnseen.No] = ("LEFT", "SOLD", true), [seenThenSold.No] = ("LEFT", "SOLD", true), [readBeforeSale.No] = ("LEFT", "SOLD", true),
            [soldThenSeen.No] = ("UNEXPECTED", "SOLD", true), [oldSaleSeen.No] = ("UNEXPECTED", "SOLD", true),
            [back.No] = ("TO_CHECK", "SALE_VOID", true), [backSeen.No] = ("FOUND", null, true), [backAfterScan.No] = ("FOUND", null, true),
            [round.No] = ("TO_CHECK", "SALE_VOID", true), [roundSeen.No] = ("FOUND", null, true),
            [added.No] = ("TO_CHECK", "ENTRY", true), [addedSeen.No] = ("FOUND", null, true),
            [arrives.No] = ("TO_CHECK", "MOVED_IN", true), [arrivesSeen.No] = ("FOUND", null, true),
            [leaves.No] = ("LEFT", "MOVED_OUT", true), [seenThenLeaves.No] = ("LEFT", "MOVED_OUT", true),
            [leavesThenSeen.No] = ("UNEXPECTED", "OTHER_BRANCH", true), [foreign.No] = ("UNEXPECTED", "OTHER_BRANCH", true),
            [outAndBack.No] = ("TO_CHECK", "MOVED_IN", true),
            [removed.No] = ("LEFT", "REMOVED", true), [seenThenRemoved.No] = ("LEFT", "REMOVED", true), [removedThenSeen.No] = ("UNEXPECTED", "REMOVED", true),
            [heavier.No] = ("MISSING", null, false), [correctedBefore.No] = ("MISSING", null, false),
            ["NO SUCH TAG"] = ("UNEXPECTED", "UNKNOWN", false),
        };
        // Plain found pieces are only counted, not listed; a piece sold before the count and not scanned is in no group.
        Assert.Equal(expected.Keys.Order(), rows.Keys.Order());
        foreach (var (code, want) in expected) Assert.True(want == Outcome(rows[code]), $"{code}: expected {want}, got {Outcome(rows[code])}");
        Assert.DoesNotContain(oldSale.No, rows.Keys);
        Assert.Equal(7m, (decimal)rows[heavier.No]["grossWt"]!); // the weight at closing
        foreach (var hidden in new[] { "tagId", "grossWt", "categoryName", "movementType" }) Assert.Null(rows[foreign.No][hidden]);

        await using var conn = Db.OpenClient(Client);
        // Every piece of the start list is in the result exactly once (unique code), and nothing changed in stock.
        Assert.Equal((18, 18), await conn.QuerySingleAsync<(int, int)>("""
            SELECT count(*)::int, count(p.id)::int FROM inventory.stock_count_start s JOIN inventory.tag t ON t.id = s.tag_id
            LEFT JOIN inventory.stock_count_piece p ON p.count_id = s.count_id AND p.code = t.tag_no WHERE s.count_id = @count
            """, new { count }));
        Assert.Equal("IN_STOCK", await conn.ExecuteScalarAsync<string>("SELECT status FROM inventory.tag WHERE id = @Id", new { still.Id }));
        Assert.Equal(7m, await conn.ExecuteScalarAsync<decimal>(
            "SELECT gross_wt FROM inventory.stock_count_piece WHERE count_id = @count AND code = @No AND outcome = 'FOUND'", new { count, heavierSeen.No }));

        // Totals per purity are the sums of the rows; a code without details counts as a piece without weight.
        var totals = (await GetAsync(count))["totals"]!.AsArray();
        var missing = totals.Single(t => (string)t!["outcome"]! == "MISSING")!;
        Assert.Equal((3, 5m + 7m + 6m), ((int)missing["pieces"]!, (decimal)missing["grossWt"]!));
        var nameless = totals.Single(t => t!["purityCode"] is null)!;
        Assert.Equal(("UNEXPECTED", 3, 0m), ((string)nameless["outcome"]!, (int)nameless["pieces"]!, (decimal)nameless["grossWt"]!));
    }

    [Fact]
    public async Task In_a_category_count_the_category_at_the_start_decides()
    {
        long chains;
        await using (var conn = Db.OpenClient(Client))
        {
            chains = await conn.ExecuteScalarAsync<long>(
                "INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix) VALUES (@C, 'Chain', 'GOLD', 'CHN') RETURNING id", new { C = $"CH{_suffix}" });
        }
        var (hidden, moved, ring) = (await PieceAsync(), await PieceAsync(), await PieceAsync());
        var (toRing, chain) = (await PieceAsync(category: chains), await PieceAsync(category: chains));
        var count = await StartAsync(_category);
        await SetCategoryAsync(hidden, chains); // must not hide a loss
        await SetCategoryAsync(moved, chains);
        await SetCategoryAsync(toRing, _category);

        Assert.Equal("FOUND", Answer(await ScanAsync(count, moved.No)));
        Assert.Equal("FOUND", Answer(await ScanAsync(count, ring.No)));
        Assert.Equal("OTHER_CATEGORY", Answer(await ScanAsync(count, chain.No)));
        await EndAsync(count, "close");
        var rows = await PiecesAsync(count);
        Assert.Equal(new[] { chain.No, hidden.No, toRing.No }.Order(), rows.Keys.Order());
        Assert.Equal(("MISSING", null, false), Outcome(rows[hidden.No]));
        Assert.Equal(("TO_CHECK", "CATEGORY"), ((string)rows[toRing.No]["outcome"]!, (string)rows[toRing.No]["why"]!));
        Assert.Equal(("UNEXPECTED", "OTHER_CATEGORY"), ((string)rows[chain.No]["outcome"]!, (string)rows[chain.No]["why"]!));
        Assert.Equal(2, await FoundAsync(count));
    }

    [Fact]
    public async Task A_sale_not_yet_committed_at_the_start_or_at_the_close_breaks_nothing()
    {
        var (first, second) = (await PieceAsync(), await PieceAsync());
        long count;
        await using (var sale = await OpenSaleAsync(first))
        {
            count = await StartAsync(); // does not wait for the sale, and still sees the piece in stock
            await sale.Tx.CommitAsync();
        }
        await using (var sale = await OpenSaleAsync(second))
        {
            await EndAsync(count, "close"); // does not wait either
            await sale.Tx.RollbackAsync();
        }
        var rows = await PiecesAsync(count);
        Assert.Equal(("LEFT", "SOLD", true), Outcome(rows[first.No])); // its movement began BEFORE the count
        Assert.Equal("MISSING", (string)rows[second.No]["outcome"]!);
        Assert.Null(rows[second.No]["sinceType"]);

        // Sold after closing: the stored result stays, and the page says so.
        var bill = await SellAsync(second);
        var row = (await PiecesAsync(count))[second.No];
        Assert.Equal(("MISSING", "SALE", (string)bill["invoiceNo"]!), ((string)row["outcome"]!, (string)row["sinceType"]!, (string)row["sinceBillNo"]!));
    }

    [Fact]
    public async Task A_missing_piece_shows_its_last_movement_and_the_estimate_that_never_became_a_bill()
    {
        var piece = await PieceAsync();
        var body = JsonSerializer.SerializeToNode(new { custName = "Asha", lines = new[] { Line(piece) } }, JsonSerializerOptions.Web)!;
        body["shown"] = (await OkAsync("calculate", body))["bill"]!["totals"]!.DeepClone();
        body["saveKey"] = Guid.NewGuid().ToString();
        var estimate = (await DataAsync(await _http.SendJsonAsync("/api/sales/estimates/save", body, _token)))["estimate"]!;
        var count = await StartAsync();
        await EndAsync(count, "close");

        var row = (await PiecesAsync(count, "MISSING"))[piece.No];
        Assert.Equal(("ENTRY", "Test Manager"), ((string)row["movementType"]!, (string)row["movementBy"]!));
        Assert.StartsWith((string)estimate["estimateNo"]!, (string)row["estimates"]!);
        Assert.EndsWith(", Asha)", (string)row["estimates"]!);
        Assert.DoesNotContain("cost", row.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        // The bill made from it: no longer "never became a bill".
        body.AsObject().Remove("shown");
        body.AsObject().Remove("saveKey");
        body["estimateId"] = (long)estimate["id"]!;
        await PostAsync(body);
        Assert.Null((await PiecesAsync(count, "MISSING"))[piece.No]["estimates"]);
    }

    // ---- scanning ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Two_pcs_scanning_the_same_pieces_at_the_same_moment_count_each_once()
    {
        var pieces = new List<Piece>();
        for (var i = 0; i < 15; i++) pieces.Add(await PieceAsync());
        var count = await StartAsync();
        var manager = await ManagerAsync();
        var answers = await Task.WhenAll(pieces.SelectMany(p => new[] { ScanAsync(count, p.No), ScanAsync(count, $" {p.No.ToLowerInvariant()} ", token: manager) }));

        Assert.All(answers, a => Assert.Equal("FOUND", Answer(a)));
        Assert.All(answers.GroupBy(a => (string)a["code"]!), g => Assert.Equal([false, true], g.Select(a => (bool)a["repeat"]!).Order()));
        var repeat = answers.First(a => (bool)a["repeat"]!);
        Assert.Contains((string)repeat["firstBy"]!, new[] { "Test Cashier", "Test Manager" });
        Assert.NotNull(repeat["firstAt"]);
        Assert.Equal((15, 30), await ScansAsync(count));
        var open = (await OpenAsync(_token))!;
        Assert.Equal(15, (int)open["scanned"]!);
        await EndAsync(count, "close");
        Assert.Equal(15, await FoundAsync(count));
    }

    [Fact]
    public async Task The_same_scan_key_is_one_scan_also_at_once_and_after_the_close()
    {
        var (a, b) = (await PieceAsync(), await PieceAsync());
        var count = await StartAsync();
        var key = Guid.NewGuid();
        var together = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ScanAsync(count, a.No, key)));
        Assert.All(together, x => Assert.Equal((a.No, "FOUND", false), ((string)x["code"]!, Answer(x), (bool)x["repeat"]!)));
        Assert.Equal((1, 1), await ScansAsync(count));

        await EndAsync(count, "close");
        // Counted, its answer was lost, sent again: still the stored answer. A new scan is refused and says who closed.
        Assert.Equal("FOUND", Answer(await ScanAsync(count, a.No, key)));
        var refused = await RefusedAsync(await SendScanAsync(count, b.No), HttpStatusCode.Conflict, MessageCodes.StockCountEnded);
        Assert.Contains("Test Manager", refused.Text);
        Assert.Equal((1, 1), await ScansAsync(count));
    }

    [Fact]
    public async Task Typed_means_that_no_scan_of_the_piece_came_from_a_scanner()
    {
        var (typedOnly, typedThenScanned) = (await PieceAsync(), await PieceAsync());
        var count = await StartAsync();
        await ScanAsync(count, typedOnly.No, typed: true);
        await ScanAsync(count, typedOnly.No, typed: true);
        await ScanAsync(count, typedThenScanned.No, typed: true);
        Assert.Equal(2, (int)(await GetAsync(count))["typed"]!);
        await ScanAsync(count, typedThenScanned.No, token: await ManagerAsync());
        await EndAsync(count, "close");

        Assert.Equal([typedOnly.No], (await PiecesAsync(count, "TYPED")).Keys);
        Assert.Equal(1, (int)(await GetAsync(count))["typed"]!);
        Assert.Equal((2, 4), await ScansAsync(count)); // both rows are kept
    }

    [Fact]
    public async Task Any_text_is_a_scan_never_an_error()
    {
        var piece = await PieceAsync();
        var count = await StartAsync();
        var long1 = piece.No + new string(' ', 60) + "X"; // cut naively this would become the piece's own number
        foreach (var text in new[] { long1, "https://example.com/" + new string('q', 300), "\u0000\tGLUED\u0000RG1RG2", "💍💍", new string('é', 39) + "💍x", "ß'; --" })
            Assert.Equal("UNKNOWN", Answer(await ScanAsync(count, text)));
        Assert.Equal("FOUND", Answer(await ScanAsync(count, $"\u0002{piece.No.ToLowerInvariant()}\r\n")));
        await RefusedAsync(await SendScanAsync(count, " \t "), HttpStatusCode.UnprocessableEntity, MessageCodes.FieldRequired);
        await EndAsync(count, "close");
        Assert.Equal(1, await FoundAsync(count));
    }

    // ---- closing -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The reason closing stays READ COMMITTED: its INSERT .. SELECT must see the scan it has just waited for. A scan that
    /// comes while closing still waits shares the lock and counts too.
    /// </summary>
    [Fact]
    public async Task A_scan_that_commits_while_closing_waits_is_in_the_result()
    {
        var (scanned, meanwhile, missing) = (await PieceAsync(), await PieceAsync(), await PieceAsync());
        var count = await StartAsync();
        await using var pc = Db.OpenAppClient(Client);
        await pc.OpenAsync();
        await using var tx = await pc.BeginTransactionAsync();
        await ActAsync(pc, tx);
        await pc.ExecuteAsync(StockCountSql.InsertScan, new
        {
            Count = count, ScanKey = Guid.NewGuid(), CodeRead = scanned.No, Code = scanned.No, Repeat = false, Typed = false, WaitedMs = 0L,
        }, tx);

        var closing = EndAsync(count, "close");
        await WaitForLocksAsync(1, closing);
        Assert.Equal("FOUND", Answer(await ScanAsync(count, meanwhile.No)));
        await WaitForLocksAsync(1, closing);
        await tx.CommitAsync();

        Assert.Equal("CLOSED", (string)(await closing)["count"]!["head"]!["status"]!);
        Assert.Equal(2, await FoundAsync(count));
        Assert.Equal([missing.No], (await PiecesAsync(count, "MISSING")).Keys);
    }

    /// <summary>Closing has its lock and is storing the result: a scan waits for it and is refused, and is in neither.</summary>
    [Fact]
    public async Task A_scan_in_the_middle_of_closing_waits_and_is_refused()
    {
        var late = await PieceAsync();
        var count = await StartAsync();
        await using var holder = Db.OpenClient(Client);
        await holder.OpenAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await holder.ExecuteAsync("LOCK TABLE inventory.stock_count_piece IN SHARE MODE", transaction: tx); // stops closing at its INSERT

        var closing = EndAsync(count, "close");
        await WaitForLocksAsync(1, closing);
        var lateScan = SendScanAsync(count, late.No);
        await WaitForLocksAsync(2, closing, lateScan);
        await tx.CommitAsync();

        await closing;
        await RefusedAsync(await lateScan, HttpStatusCode.Conflict, MessageCodes.StockCountEnded);
        Assert.Equal((0, 0), await ScansAsync(count));
        Assert.Equal([late.No], (await PiecesAsync(count, "MISSING")).Keys);
    }

    [Fact]
    public async Task Two_people_closing_or_starting_at_once_make_one_result_and_one_count()
    {
        await PieceAsync();
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        var starts = await Task.WhenAll(StartResponseAsync(null, await ManagerAsync()), StartResponseAsync(null, admin));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], starts.Select(s => s.StatusCode).Order());
        await RefusedAsync(starts.Single(s => s.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict, MessageCodes.StockCountAlreadyOpen);
        var count = (long)(await OpenAsync(_token))!["id"]!;

        var ends = await Task.WhenAll(EndAsync(count, "close"), EndAsync(count, "close", token: admin));
        Assert.Equal([false, true], ends.Select(e => (bool)e["alreadyEnded"]!).Order());
        Assert.True(JsonNode.DeepEquals(ends[0]["count"], ends[1]["count"]));
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM inventory.stock_count_piece WHERE count_id = @count", new { count }));

        await RefusedAsync(await SendEndAsync(count, "cancel", "Changed my mind"), HttpStatusCode.Conflict, MessageCodes.StockCountEnded);
        await StartAsync(); // and the branch may start the next one
    }

    [Fact]
    public async Task A_cancelled_count_needs_a_reason_and_keeps_what_was_missing()
    {
        var piece = await PieceAsync();
        var count = await StartAsync();
        await RefusedAsync(await SendEndAsync(count, "cancel", "  "), HttpStatusCode.UnprocessableEntity, MessageCodes.StockCountReasonRequired);
        var head = (await EndAsync(count, "cancel", "Fire drill"))["count"]!["head"]!;
        Assert.Equal(("CANCELLED", "Fire drill", "Test Manager"), ((string)head["status"]!, (string)head["cancelReason"]!, (string)head["endedBy"]!));
        Assert.Equal([piece.No], (await PiecesAsync(count, "MISSING")).Keys);
        Assert.Null(await OpenAsync(_token));
        var row = (await ListAsync(await ManagerAsync())).Single()!;
        Assert.Equal((count, "CANCELLED", 1, 0, 0), ((long)row["id"]!, (string)row["status"]!, (int)row["missing"]!, (int)row["toCheck"]!, (int)row["unexpected"]!));
    }

    // ---- rights ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task While_it_is_open_only_someone_who_may_close_sees_what_is_missing()
    {
        await PieceAsync();
        var count = await StartAsync();
        var auditor = await SignInAsync(RoleLogins.Auditor, _branch);

        // The cashier's whole view of a count: nothing in it is worked out from the start list.
        var open = (await OpenAsync(_token))!.AsObject();
        Assert.Equal(["categoryName", "fromEarlierDay", "id", "scanned", "scannedByMe", "startedAt", "startedBy", "startedOn"], open.Select(p => p.Key).Order());
        Assert.Equal(["answer", "billNo", "categoryName", "code", "firstAt", "firstBy", "grossWt", "purityCode", "removedReason", "repeat"],
            (await ScanAsync(count, "X1")).AsObject().Select(p => p.Key).Order());

        var seen = await GetAsync(count, auditor);
        Assert.Equal("OPEN", (string)seen["head"]!["status"]!);
        foreach (var hidden in new[] { "totals", "typed", "moved", "scanners" }) Assert.Null(seen[hidden]);
        Assert.Null((await ListAsync(auditor)).Single()!["missing"]);
        await RefusedAsync(await SendPiecesAsync(count, "MISSING", auditor), HttpStatusCode.Forbidden, MessageCodes.PermissionDenied);
        Assert.Single(await PiecesAsync(count, "MISSING")); // the manager

        await EndAsync(count, "close");
        Assert.Single(await PiecesAsync(count, "MISSING", auditor));
        Assert.Equal(HttpStatusCode.Forbidden, (await SendPiecesAsync(count, "MISSING", _token)).StatusCode); // the cashier, never
    }

    [Fact]
    public async Task Another_branch_has_its_own_count_and_never_reaches_this_one()
    {
        var count = await StartAsync();
        var other = await SignInAsync(RoleLogins.Owner, await NewBranchAsync($"OC{_suffix}", "24"));
        foreach (var response in new[]
        {
            await SendScanAsync(count, "X1", token: other), await SendEndAsync(count, "close", null, other), await SendEndAsync(count, "cancel", "x", other),
            await SendPiecesAsync(count, "MISSING", other), await _http.SendJsonAsync($"{Counts}/{count}", null, other, HttpMethod.Get),
        }) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(await OpenAsync(other));
        Assert.Empty(await ListAsync(other));
        await StartAsync(token: other); // one open count per BRANCH
    }

    [Fact]
    public async Task The_database_refuses_every_change_of_a_count_its_scans_and_its_result()
    {
        await PieceAsync();
        var count = await StartAsync();
        await ScanAsync(count, "X1");
        const string Piece = """
            INSERT INTO inventory.stock_count_piece (count_id, code, outcome, why, in_start, moved, scanned_at, typed)
            VALUES (@count, 'LATE', 'UNEXPECTED', 'UNKNOWN', FALSE, FALSE, NOW(), FALSE)
            """;
        await DbRefusesAsync("CFS09", Piece, count); // no result while it is open
        await DbRefusesAsync("CFS09", "INSERT INTO inventory.stock_count_start (count_id, tag_id) VALUES (@count, 1)", count); // no late start list
        await DbRefusesAsync("CFS06", "UPDATE inventory.stock_count SET category_id = NULL, started_on = started_on - 1 WHERE id = @count", count);
        await EndAsync(count, "close");

        await DbRefusesAsync("CFS06", "UPDATE inventory.stock_count SET status = 'OPEN', ended_on = NULL, ended_at = NULL, ended_by = NULL WHERE id = @count", count);
        await DbRefusesAsync("CFS06", "UPDATE inventory.stock_count SET status = 'CANCELLED', cancel_reason = 'x' WHERE id = @count", count);
        await DbRefusesAsync("CFS09", Piece, count);
        await DbRefusesAsync("CFS07", """
            INSERT INTO inventory.stock_count_scan (count_id, scan_key, code_read, code, answer, typed, read_at)
            VALUES (@count, gen_random_uuid(), 'X2', 'X2', 'UNKNOWN', FALSE, NOW())
            """, count);
        await DbRefusesAsync("42501", "DELETE FROM inventory.stock_count WHERE id = @count", count);
        await DbRefusesAsync("CFS06", "DELETE FROM inventory.stock_count WHERE id = @count", count, owner: true);
        foreach (var table in new[] { "stock_count_scan", "stock_count_start", "stock_count_piece" })
        {
            foreach (var sql in new[] { $"UPDATE inventory.{table} SET count_id = count_id WHERE count_id = @count", $"DELETE FROM inventory.{table} WHERE count_id = @count" })
            {
                await DbRefusesAsync("42501", sql, count);              // the API's login: no such right (D17)
                await DbRefusesAsync("CFS08", sql, count, owner: true); // the owner's: the trigger
            }
            await DbRefusesAsync("CFS08", $"TRUNCATE inventory.{table}", count, owner: true);
        }
    }

    [Fact]
    public async Task At_2000_utc_it_starts_on_the_next_indian_day_and_warns_from_the_day_after()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 3, 31, 20, 0, 0, TimeSpan.Zero)); // 01:30 on 1 April in India
        await using var app = Db.CreateClockedApp(clock);
        var http = app.CreateClient();
        var count = (long)(await DataAsync(await http.SendJsonAsync($"{Counts}/start", new { }, await ManagerAsync())))["head"]!["id"]!;
        async Task<(string, bool)> Now()
        {
            var open = (await DataAsync(await http.SendJsonAsync($"{Counts}/open", null, _token, HttpMethod.Get)))["count"]!;
            return ((string)open["startedOn"]!, (bool)open["fromEarlierDay"]!);
        }
        Assert.Equal(("2027-04-01", false), await Now());
        clock.SetUtcNow(new DateTimeOffset(2027, 4, 1, 18, 29, 0, TimeSpan.Zero)); // 23:59 IST
        Assert.Equal(("2027-04-01", false), await Now());
        clock.SetUtcNow(new DateTimeOffset(2027, 4, 1, 20, 0, 0, TimeSpan.Zero));
        Assert.Equal(("2027-04-01", true), await Now());
        var ended = await DataAsync(await http.SendJsonAsync($"{Counts}/{count}/close", new { }, await ManagerAsync()));
        Assert.Equal(("2027-04-02", false), ((string)ended["count"]!["head"]!["endedOn"]!, (bool)ended["count"]!["head"]!["fromEarlierDay"]!));
    }

    // ---- speed -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// 2,000 pieces scanned by two PCs into a shop of 5,000. The times are only reported (CI machines vary too much); what is
    /// checked is the reason they stay flat: both reads that run per piece use an index.
    /// </summary>
    [Fact]
    public async Task Two_thousand_scans_are_all_counted_and_each_lookup_uses_an_index()
    {
        await using var owner = Db.OpenClient(Client);
        await owner.OpenAsync();
        var codes = (await owner.QueryAsync<string>("""
            WITH t AS (
                INSERT INTO inventory.tag (tag_no, branch_id, category_id, purity_id, touch_percent, gross_wt, stone_wt, net_wt, fine_wt, making_type, making_value, received_on)
                SELECT 'SPD' || @_suffix || lpad(n::text, 5, '0'), @_branch, @_category, @_purity, 91.6, 5, 0, 5, 4.58, 'FIXED', 100, CURRENT_DATE FROM generate_series(1, 5000) n
                RETURNING id, tag_no, branch_id
            ), m AS (
                INSERT INTO inventory.stock_movement (tag_id, movement_type, to_branch_id, gross_wt, net_wt, fine_wt) SELECT id, 'ENTRY', branch_id, 5, 5, 4.58 FROM t
            ) SELECT tag_no FROM t ORDER BY tag_no LIMIT 2000
            """, new { _suffix, _branch, _category, _purity })).AsList();
        await owner.ExecuteAsync("ANALYZE inventory.tag; ANALYZE inventory.stock_movement");

        var watch = Stopwatch.StartNew();
        var count = await StartAsync();
        output.WriteLine($"start (5,000 pieces): {watch.ElapsedMilliseconds} ms");
        var times = new ConcurrentQueue<double>();
        var manager = await ManagerAsync();
        watch.Restart();
        await Task.WhenAll(new[] { _token, manager }.Select((token, pc) => Task.Run(async () =>
        {
            foreach (var code in codes.Where((_, i) => i % 2 == pc))
            {
                var one = Stopwatch.GetTimestamp();
                Assert.Equal("FOUND", Answer(await ScanAsync(count, code, token: token)));
                times.Enqueue(Stopwatch.GetElapsedTime(one).TotalMilliseconds);
            }
        })));
        var all = times.ToList();
        output.WriteLine($"2,000 scans by 2 PCs: {watch.ElapsedMilliseconds} ms; per scan {Spread(all)}; first 200 {Spread(all.Take(200))}; last 200 {Spread(all.TakeLast(200))}");
        watch.Restart();
        var live = await GetAsync(count);
        output.WriteLine($"live totals: {watch.ElapsedMilliseconds} ms");
        watch.Restart();
        await EndAsync(count, "close");
        output.WriteLine($"close: {watch.ElapsedMilliseconds} ms");
        Assert.Equal(3000, live["totals"]!.AsArray().Where(t => (string)t!["outcome"]! == "MISSING").Sum(t => (int)t!["pieces"]!));
        Assert.Equal(2000, await FoundAsync(count));

        var args = new { Count = count, Branch = _branch, Code = codes[7], CodeRead = codes[7], ScanKey = Guid.NewGuid(), Repeat = false, Typed = false, WaitedMs = 0L };
        var lookup = string.Join('\n', await owner.QueryAsync<string>("EXPLAIN " + StockCountSql.InsertScan, args));
        Assert.Contains("tag_tag_no_key", lookup);
        Assert.DoesNotContain("Seq Scan on tag", lookup);
        var latest = string.Join('\n', await owner.QueryAsync<string>(
            $"EXPLAIN SELECT mv.id FROM inventory.tag t LEFT JOIN LATERAL ({StockCountSql.LatestMovement}) mv ON TRUE WHERE t.id = 1", args));
        Assert.Contains("idx_inventory_movement_tag", latest);
        Assert.DoesNotContain("Seq Scan on stock_movement", latest);

        static string Spread(IEnumerable<double> values)
        {
            var sorted = values.Order().ToList();
            return string.Create(CultureInfo.InvariantCulture, $"median {sorted[sorted.Count / 2]:0.0} ms, 95% {sorted[(int)(sorted.Count * 0.95)]:0.0} ms");
        }
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------------

    private sealed record Piece(long Id, string No);

    private async Task<string> ManagerAsync() => _managerToken ??= await SignInAsync(RoleLogins.Manager, _branch);

    /// <summary>A 5 g piece entered through the API, so it has its ENTRY movement.</summary>
    private async Task<Piece> PieceAsync(long? category = null, string? token = null)
    {
        var saved = await DataAsync(await _http.SendJsonAsync("/api/stock/tags/save",
            new { header = new { categoryId = category ?? _category, purityId = _purity, grossWt = 5m, makingType = "FIXED", makingValue = 100m } }, token ?? await ManagerAsync()));
        return new Piece((long)saved["tag"]!["id"]!, (string)saved["tag"]!["tagNo"]!);
    }

    private async Task<int> VersionAsync(Piece p)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<int>("SELECT row_version FROM inventory.tag WHERE id = @Id", new { p.Id });
    }

    private object Line(Piece p, int version = 1) => new { tagId = p.Id, tagRowVersion = version };

    private async Task<JsonNode> SellAsync(Piece p) =>
        await PostAsync(JsonSerializer.SerializeToNode(new { lines = new[] { Line(p, await VersionAsync(p)) } }, JsonSerializerOptions.Web)!);

    /// <summary>Prices, holds (paid by card) and posts a bill.</summary>
    private async Task<JsonNode> PostAsync(JsonNode body)
    {
        var net = (decimal)(await OkAsync("calculate", body))["bill"]!["totals"]!["netPayable"]!;
        body["payments"] = JsonSerializer.SerializeToNode(new[] { new { mode = "CARD", amount = net } });
        var held = (await OkAsync("save", body))["bill"]!;
        return (await OkAsync($"{(long)held["id"]!}/post", new { rowVersion = (int)held["rowVersion"]! }))["bill"]!;
    }

    private Task<JsonNode> VoidAsync(JsonNode bill) => OkAsync($"{(long)bill["id"]!}/void", new
    {
        rowVersion = (int)bill["rowVersion"]!, reason = "Wrong customer", oldGoldReturned = false,
        refunds = new[] { new { mode = "CARD", amount = (decimal)bill["totals"]!["paidTotal"]! } },
    });

    private async Task MoveAsync(Piece p, long to, string? token = null) => await DataAsync(await _http.SendJsonAsync(
        $"/api/stock/tags/{p.Id}/transfer", new { rowVersion = await VersionAsync(p), toBranchId = to }, token ?? await ManagerAsync()));

    private async Task RemoveAsync(Piece p) => await DataAsync(await _http.SendJsonAsync(
        $"/api/stock/tags/{p.Id}/remove", new { rowVersion = await VersionAsync(p), reason = "Melted" }, await ManagerAsync()));

    private Task CorrectWeightAsync(Piece p, decimal gross) => EditAsync(p, _category, gross);
    private Task SetCategoryAsync(Piece p, long category) => EditAsync(p, category, 5m);

    private async Task EditAsync(Piece p, long category, decimal gross) => await DataAsync(await _http.SendJsonAsync("/api/stock/tags/save", new
    {
        header = new { id = p.Id, rowVersion = await VersionAsync(p), categoryId = category, purityId = _purity, grossWt = gross, makingType = "FIXED", makingValue = 100m },
    }, await ManagerAsync()));

    private sealed record OpenSale(NpgsqlConnection Conn, NpgsqlTransaction Tx) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Tx.DisposeAsync();
            await Conn.DisposeAsync();
        }
    }

    /// <summary>A sale in the middle of its transaction: the tag is claimed and its movement written, nothing is committed.</summary>
    private async Task<OpenSale> OpenSaleAsync(Piece p)
    {
        var conn = Db.OpenAppClient(Client);
        await conn.OpenAsync();
        var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx);
        await conn.ExecuteAsync("""
            UPDATE inventory.tag SET status = 'SOLD' WHERE id = @Id;
            INSERT INTO inventory.stock_movement (tag_id, movement_type, from_branch_id, gross_wt, net_wt, fine_wt, ref_doc_type, ref_doc_id)
            VALUES (@Id, 'SALE', @_branch, 5, 5, 4.58, 'test', 1)
            """, new { p.Id, _branch }, tx);
        return new OpenSale(conn, tx);
    }

    private Task ActAsync(NpgsqlConnection conn, NpgsqlTransaction tx) =>
        conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = Client.UserId }, tx);

    private async Task WaitForLocksAsync(int waiting, params Task[] running)
    {
        await using var monitor = Db.OpenClient(Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await monitor.ExecuteScalarAsync<int>(
                   "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < waiting)
        {
            Assert.False(running.Any(r => r.IsCompleted), "It finished without waiting.");
            await Task.Delay(10, timeout.Token);
        }
    }

    private async Task<HttpResponseMessage> StartResponseAsync(long? category, string token) =>
        await _http.SendJsonAsync($"{Counts}/start", new { categoryId = category }, token);

    private async Task<long> StartAsync(long? category = null, string? token = null) =>
        (long)(await DataAsync(await StartResponseAsync(category, token ?? await ManagerAsync())))["head"]!["id"]!;

    private Task<HttpResponseMessage> SendScanAsync(long count, string code, Guid? key = null, bool typed = false, long waitedMs = 0, string? token = null) =>
        _http.SendJsonAsync($"{Counts}/{count}/scans", new { scanKey = key ?? Guid.NewGuid(), code, typed, waitedMs }, token ?? _token);

    private async Task<JsonNode> ScanAsync(long count, string code, Guid? key = null, bool typed = false, long waitedMs = 0, string? token = null) =>
        await DataAsync(await SendScanAsync(count, code, key, typed, waitedMs, token));

    private static string Answer(JsonNode scan) => (string)scan["answer"]!;

    private async Task<HttpResponseMessage> SendEndAsync(long count, string action, string? reason, string? token = null) =>
        await _http.SendJsonAsync($"{Counts}/{count}/{action}", new { reason }, token ?? await ManagerAsync());

    private async Task<JsonNode> EndAsync(long count, string action, string? reason = null, string? token = null) =>
        await DataAsync(await SendEndAsync(count, action, reason, token));

    private async Task<JsonNode> GetAsync(long count, string? token = null) =>
        await DataAsync(await _http.SendJsonAsync($"{Counts}/{count}", null, token ?? await ManagerAsync(), HttpMethod.Get));

    private async Task<JsonNode?> OpenAsync(string token) =>
        (await DataAsync(await _http.SendJsonAsync($"{Counts}/open", null, token, HttpMethod.Get)))["count"];

    private async Task<JsonArray> ListAsync(string token) => (await DataAsync(await _http.SendJsonAsync($"{Counts}/list", new { }, token))).AsArray();

    private Task<HttpResponseMessage> SendPiecesAsync(long count, string? group, string token) =>
        _http.SendJsonAsync($"{Counts}/{count}/pieces", new { group, page = new { index = 0, size = 500 } }, token);

    private async Task<Dictionary<string, JsonNode>> PiecesAsync(long count, string? group = null, string? token = null) =>
        (await DataAsync(await SendPiecesAsync(count, group, token ?? await ManagerAsync()))).AsArray().ToDictionary(r => (string)r!["code"]!, r => r!);

    private static (string, string?, bool) Outcome(JsonNode row) => ((string)row["outcome"]!, (string?)row["why"], (bool)row["moved"]!);

    private async Task<int> FoundAsync(long count) =>
        (await GetAsync(count))["totals"]!.AsArray().Where(t => (string)t!["outcome"]! == "FOUND").Sum(t => (int)t!["pieces"]!);

    /// <summary>Codes counted, and all scans stored.</summary>
    private async Task<(int Counted, int All)> ScansAsync(long count)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.QuerySingleAsync<(int, int)>(
            "SELECT (count(*) FILTER (WHERE NOT is_repeat))::int, count(*)::int FROM inventory.stock_count_scan WHERE count_id = @count", new { count });
    }

    private static async Task<ApiMessage> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal(code, message.Code);
        Assert.NotEqual(code, message.Text); // it has a seeded text
        Assert.DoesNotContain("{{", message.Text);
        return message;
    }

    private async Task DbRefusesAsync(string state, string sql, long count, bool owner = false)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx);
        var error = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { count }, tx));
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }
}
