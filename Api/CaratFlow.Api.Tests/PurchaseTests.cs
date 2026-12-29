using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Purchases (D27, migration 132) through the endpoints, with the API running as <c>caratflow_app</c> (D17). The figures are the plan's
/// example: 10 rings, 52.400 g gross, 2.400 g stones, 50.000 g net, charged at 94 % = 47.000 g fine at ₹13,000 = ₹6,11,000, stones
/// ₹9,000, so ₹6,20,000 before and ₹6,38,600 with 3 % GST. A ring of 5.120 g costs 5.120 / 50 of ₹6,20,000 = ₹63,488.00.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PurchaseTests(PostgresFixture db) : InvoiceTestBase(db), IAsyncLifetime
{
    private const string Url = "/api/purchases";
    private string _manager = "", _owner = "";
    private long _supplier;

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _manager = await SignInAsync(RoleLogins.Manager, _branch);
        _owner = await SignInAsync(RoleLogins.Owner, _branch);
        _supplier = await NewSupplierAsync("24");
    }

    // ---- the bill --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_bill_is_stored_as_on_the_paper_and_the_shop_owes_it()
    {
        var key = Guid.NewGuid();
        var saved = await DataAsync(await SaveAsync(Bill(), key: key));
        var bill = saved["detail"]!["bill"]!;
        Assert.Matches($"^{_prefix}/P[0-9]{{4}}/000001$", (string)bill["billNo"]!);
        Assert.Equal((620000m, 18600m, "INTRA", 638600m, 10, 0, 50m), (Dec(bill, "goodsAmount"), Dec(bill, "gstAmount"), (string)bill["gstKind"]!,
            Dec(bill, "totalAmount"), (int)bill["pieces"]!, (int)bill["taggedPieces"]!, Dec(bill, "netWt")));
        var line = Assert.Single(saved["detail"]!["lines"]!.AsArray())!;
        Assert.Equal((45.8m, 47m, 620000m), (Dec(line, "fineWt"), Dec(line, "chargedFineWt"), Dec(line, "amount")));

        // A lost answer: the same key answers the same bill, and the shop owes it once.
        var again = await DataAsync(await SaveAsync(Bill(), key: key));
        Assert.Equal((true, Id(bill)), ((bool)again["alreadySaved"]!, Id(again["detail"]!["bill"]!)));
        var account = await AccountAsync();
        Assert.Equal((638600m, 0m), (Dec(account, "balance"), Dec(account, "customerBalance")));
        Assert.Single(account["lines"]!.AsArray());
        Assert.Equal(Id(bill), Id(Assert.Single((await ListAsync("OPEN"))["bills"]!.AsArray())!));
    }

    [Fact]
    public async Task What_does_not_add_up_is_refused_at_its_field_and_nothing_is_stored()
    {
        async Task FailsAsync(string code, string field, JsonObject body)
        {
            var message = await RefusedAsync(await SaveAsync(body), HttpStatusCode.UnprocessableEntity);
            Assert.Equal((code, field), (message.Code, message.Field));
        }
        await FailsAsync(MessageCodes.PurchaseTotalMismatch, "totals.totalAmount", Bill(total: 638000m));
        await FailsAsync(MessageCodes.PurchaseAmountMismatch, "lines.add[0].amount", Bill(change: l => l["amount"] = 620000.01m));
        await FailsAsync(MessageCodes.NetWeightNotPositive, "lines.add[0].stoneWt", Bill(change: l => l["stoneWt"] = 52.4m));
        await FailsAsync(MessageCodes.TooManyDecimals, "lines.add[0].grossWt", Bill(change: l => l["grossWt"] = 52.4001m));
        await FailsAsync(MessageCodes.PurchaseRoundOff, "totals.roundOff", Bill(roundOff: 11m, total: 638611m));
        await FailsAsync(MessageCodes.PurchaseDateFuture, "header.supplierBillDate", Bill(date: "2099-01-01"));
        var noGstin = await NewSupplierAsync(null);
        await FailsAsync(MessageCodes.PurchaseGstNoGstin, "totals.gstAmount", Bill(supplier: noGstin));
        await FailsAsync(MessageCodes.SupplierNotFound, "header.supplierId", Bill(supplier: await NewPartyAsync("24", null)));
        var empty = Bill();
        empty["lines"] = new JsonObject { ["add"] = new JsonArray() };
        await FailsAsync(MessageCodes.PurchaseNoLines, "lines", empty);
        Assert.Empty((await ListAsync("ALL"))["bills"]!.AsArray());
        Assert.Equal(0m, Dec(await AccountAsync(), "balance"));
    }

    [Fact]
    public async Task Without_a_rate_the_amount_is_typed_and_another_state_is_igst()
    {
        var other = await NewSupplierAsync("27");
        var bill = (await DataAsync(await SaveAsync(Bill(supplier: other, roundOff: -0.5m, total: 638599.50m, change: l =>
        {
            l["ratePerGram"] = null;
            l["chargedPercent"] = null; // then the purity's own touch
            l["extraAmount"] = null;
        }))))["detail"]!;
        Assert.Equal(("INTER", 638599.50m), ((string)bill["bill"]!["gstKind"]!, Dec(bill["bill"]!, "totalAmount")));
        Assert.Equal((91.6m, 45.8m), (Dec(bill["lines"]![0]!, "chargedPercent"), Dec(bill["lines"]![0]!, "chargedFineWt")));
    }

    [Fact]
    public async Task The_same_paper_is_entered_once_however_its_number_is_typed()
    {
        var first = Id((await DataAsync(await SaveAsync(Bill(no: "A-12/26"))))["detail"]!["bill"]!);
        var refused = await RefusedAsync(await SaveAsync(Bill(no: " a 12 26 ")), HttpStatusCode.UnprocessableEntity);
        Assert.Equal((MessageCodes.PurchaseBillExists, "header.supplierBillNo"), (refused.Code, refused.Field));
        Assert.Contains($"{_prefix}/P", refused.Text);
        await DataAsync(await SaveAsync(Bill(no: "A-12/26", supplier: await NewSupplierAsync("24")))); // another supplier's
        await DataAsync(await CancelAsync(first, "Typed wrong"));
        await DataAsync(await SaveAsync(Bill(no: "A-12/26"))); // the cancelled one does not count
    }

    [Fact]
    public async Task Book_1_bill_11_is_not_book_11_bill_1()
    {
        await DataAsync(await SaveAsync(Bill(no: "1/11")));
        await DataAsync(await SaveAsync(Bill(no: "11/1")));
        await RefusedAsync(await SaveAsync(Bill(no: "1 - 11")), HttpStatusCode.UnprocessableEntity);
    }

    // ---- tagging ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Pieces_count_down_and_their_costs_add_up_to_the_bill()
    {
        var (bill, line) = await StoredAsync();
        var first = (await DataAsync(await TagAsync(line, 5.120m, cost: 1m)))["tag"]!; // a typed cost is not taken
        Assert.Equal((63488.00m, _supplier, bill), (Dec(first, "costAmount"), (long)first["supplierId"]!, (long)first["purchaseBillId"]!));
        for (var i = 0; i < 8; i++) await DataAsync(await TagAsync(line, 4.997m));
        var left = await DataAsync(await _http.SendJsonAsync($"{Url}/lines/{line}", null, _manager, HttpMethod.Get));
        Assert.Equal((1, 4.904m), ((int)left["piecesLeft"]!, Dec(left, "netWtLeft")));

        // Too heavy for what is left (0.010 g per piece of the line is allowed), then the last one takes the rest of the price.
        var heavy = await RefusedAsync(await TagAsync(line, 5.005m), HttpStatusCode.UnprocessableEntity);
        Assert.Equal((MessageCodes.PurchaseWeightOver, "header.grossWt"), (heavy.Code, heavy.Field));
        await DataAsync(await TagAsync(line, 4.910m));
        var detail = await DetailAsync(bill);
        Assert.Equal(620000m, detail["tags"]!.AsArray().Sum(t => Dec(t!, "costAmount")));
        Assert.Equal((10, 10), ((int)detail["bill"]!["taggedPieces"]!, detail["tags"]!.AsArray().Count));
        Assert.Equal(MessageCodes.PurchaseLineFull, (await RefusedAsync(await TagAsync(line, 0.001m), HttpStatusCode.Conflict)).Code);
        Assert.Empty((await ListAsync("OPEN"))["bills"]!.AsArray());
        Assert.Equal(MessageCodes.PurchaseHasTags, (await RefusedAsync(await CancelAsync(bill, "x"), HttpStatusCode.Conflict)).Code);
    }

    /// <summary>25 g typed for 5 g and corrected: the cost follows the weight. What the bill says about a piece stays.</summary>
    [Fact]
    public async Task A_corrected_weight_is_counted_and_costed_again_and_the_link_stays()
    {
        var (_, line) = await StoredAsync();
        var tag = (await DataAsync(await TagAsync(line, 25m)))["tag"]!;
        Assert.Equal(310000m, Dec(tag, "costAmount"));
        tag = (await DataAsync(await TagAsync(null, 5m, edit: tag)))["tag"]!;
        Assert.Equal((62000m, line), (Dec(tag, "costAmount"), (long)tag["purchaseLineId"]!));
        Assert.Equal(MessageCodes.PurchaseLineFull, (await RefusedAsync(await TagAsync(null, 51m, edit: tag), HttpStatusCode.Conflict)).Code);

        var purity = await NewPurityAsync(75m);
        var refused = await RefusedAsync(await TagAsync(null, 5m, edit: tag, purity: purity), HttpStatusCode.UnprocessableEntity);
        Assert.Equal((MessageCodes.PurchaseTagMismatch, "header.categoryId"), (refused.Code, refused.Field));
        // A cashier sees the piece, and neither its cost nor its bill.
        var seen = (await DataAsync(await _http.SendJsonAsync($"/api/stock/tags/{tag["id"]}", null, _token, HttpMethod.Get))).AsObject();
        Assert.All(["costAmount", "purchaseLineId", "purchaseBillId", "purchaseBillNo"], f => Assert.False(seen.ContainsKey(f), f));
    }

    [Fact]
    public async Task What_never_gets_a_tag_is_closed_once_with_a_reason()
    {
        var (bill, line) = await StoredAsync();
        await DataAsync(await TagAsync(line, 5m));
        Assert.Equal(MessageCodes.FieldRequired, (await RefusedAsync(await CloseAsync(line, " "), HttpStatusCode.UnprocessableEntity)).Code);
        for (var i = 0; i < 2; i++) // the same words again: done already
        {
            var closed = (await DataAsync(await CloseAsync(line, "Nine were missing")))["lines"]![0]!;
            Assert.Equal((9, "Nine were missing"), ((int)closed["closedPieces"]!, (string)closed["closeReason"]!));
        }
        Assert.Equal(MessageCodes.PurchaseLineClosed, (await RefusedAsync(await CloseAsync(line, "Something else"), HttpStatusCode.Conflict)).Code);
        Assert.Equal(MessageCodes.PurchaseLineClosed, (await RefusedAsync(await TagAsync(line, 5m), HttpStatusCode.Conflict)).Code);
        Assert.Empty((await ListAsync("OPEN"))["bills"]!.AsArray());
        Assert.Equal(638600m, Dec(await AccountAsync(), "balance")); // the shop still owes the whole bill
        Assert.Equal(9, (int)(await DetailAsync(bill))["bill"]!["closedPieces"]!);
    }

    [Fact]
    public async Task A_cancelled_bill_is_owed_no_more_and_nothing_can_be_tagged_from_it()
    {
        var (bill, line) = await StoredAsync();
        for (var i = 0; i < 2; i++) await DataAsync(await CancelAsync(bill, "Typed wrong"));
        Assert.Equal(MessageCodes.PurchaseCancelled, (await RefusedAsync(await CancelAsync(bill, "Something else"), HttpStatusCode.Conflict)).Code);
        Assert.Equal(MessageCodes.PurchaseLineClosed, (await RefusedAsync(await TagAsync(line, 5m), HttpStatusCode.Conflict)).Code);
        var account = await AccountAsync();
        Assert.Equal(0m, Dec(account, "balance"));
        Assert.Equal(["BILL", "BILL_CANCEL"], account["lines"]!.AsArray().Select(l => (string)l!["kind"]!));
    }

    // ---- at the same moment ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Two_people_never_tag_the_same_last_piece()
    {
        var (bill, line) = await StoredAsync(pieces: 3, change: l => { l["grossWt"] = 15m; l["stoneWt"] = 0m; l["ratePerGram"] = null; });
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => TagAsync(line, 5m, token: i % 2 == 0 ? _manager : _owner)));
        Assert.Equal(3, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
        foreach (var refused in answers.Where(a => a.StatusCode != HttpStatusCode.OK))
            Assert.Contains((await refused.ReadAsync<object>()).Messages[0].Code, new[] { MessageCodes.PurchaseLineFull, MessageCodes.PurchaseWeightOver });
        Assert.Equal(620000m, (await DetailAsync(bill))["tags"]!.AsArray().Sum(t => Dec(t!, "costAmount")));
    }

    [Fact]
    public async Task The_same_bill_sent_at_once_is_stored_once_and_a_cancel_never_crosses_a_tag()
    {
        var key = Guid.NewGuid();
        var ids = new HashSet<long>();
        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SaveAsync(Bill(), key: key))))
            ids.Add(Id((await DataAsync(answer))["detail"]!["bill"]!));
        Assert.Single(ids);
        for (var i = 0; i < 4; i++)
        {
            var (bill, line) = await StoredAsync(no: $"R{i}");
            var (tag, cancel) = (TagAsync(line, 5m), CancelAsync(bill, "Typed wrong"));
            await Task.WhenAll(tag, cancel);
            Assert.True((await tag).IsSuccessStatusCode != (await cancel).IsSuccessStatusCode, $"tag {(await tag).StatusCode}, cancel {(await cancel).StatusCode}");
        }
    }

    // ---- who, where, and the database itself -----------------------------------------------------------------------------

    [Fact]
    public async Task Another_branch_sees_only_that_the_supplier_is_owed()
    {
        var (bill, line) = await StoredAsync();
        var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"PU{_suffix}", "24", NewPrefix()));
        await RefusedAsync(await _http.SendJsonAsync($"{Url}/{bill}", null, other, HttpMethod.Get), HttpStatusCode.NotFound);
        await RefusedAsync(await _http.SendJsonAsync($"{Url}/lines/{line}", null, other, HttpMethod.Get), HttpStatusCode.NotFound);
        await RefusedAsync(await CancelAsync(bill, "x", other), HttpStatusCode.NotFound);
        await RefusedAsync(await CloseAsync(line, "x", other), HttpStatusCode.NotFound);
        await RefusedAsync(await TagAsync(line, 5m, token: other), HttpStatusCode.NotFound);
        var seen = Assert.Single((await AccountAsync(other))["lines"]!.AsArray())!;
        Assert.Equal(638600m, Dec(seen, "amount"));
        Assert.Null(seen["billId"]);
    }

    [Fact]
    public async Task The_app_login_can_neither_change_a_bill_nor_the_account_nor_a_pieces_link()
    {
        var (_, line) = await StoredAsync();
        await DataAsync(await TagAsync(line, 5m));
        foreach (var sql in new[]
        {
            "UPDATE purchase.bill SET total_amount = 1", "DELETE FROM purchase.bill_line WHERE id = @line", "UPDATE purchase.account_entry SET amount = 1",
            "INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, created_at, created_by) VALUES (1, 1, CURRENT_DATE, 'BILL', 1, NOW(), 'x')",
            "UPDATE purchase.bill_number_series SET last_no = 1",
        }) await DbRefusesAsync("42501", sql, line, owner: false);
        await DbRefusesAsync("CFB07", "UPDATE inventory.tag SET purchase_line_id = NULL WHERE purchase_line_id = @line", line, owner: false);
        foreach (var sql in new[] { "UPDATE purchase.bill_line SET pieces = 1 WHERE id = @line", "TRUNCATE purchase.line_close" })
            await DbRefusesAsync("CFB01", sql, line, owner: true);
        // The touch of a purity that stands on a bill is locked, also before the first tag.
        var purity = await NewPurityAsync(75m);
        await StoredAsync(no: "T1", change: l => { l["purityId"] = purity; l["chargedPercent"] = 94m; });
        await DbRefusesAsync("CFS03", $"UPDATE core.metal_purities SET touch_percent = 74 WHERE id = {purity}", line, owner: true);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private static decimal Dec(JsonNode node, string field) => (decimal)node[field]!;
    private static long Id(JsonNode node) => (long)node["id"]!;

    private async Task<long> NewSupplierAsync(string? state)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.parties (party_code, name, is_supplier, state_code, gstin) VALUES (@Code, 'Shree Wholesale', TRUE, @state, @Gstin) RETURNING id
            """, new { Code = $"SP{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}", state, Gstin = state is null ? null : PostgresFixture.FakeGstin(state) });
    }

    private JsonObject Bill(string? no = null, long? supplier = null, string? date = null, int pieces = 10, decimal roundOff = 0m, decimal total = 638600m, Action<JsonObject>? change = null)
    {
        var line = new JsonObject
        {
            ["categoryId"] = _category, ["purityId"] = _purity, ["pieces"] = pieces, ["grossWt"] = 52.4m, ["stoneWt"] = 2.4m, ["chargedPercent"] = 94m,
            ["ratePerGram"] = 13000m, ["extraAmount"] = 9000m, ["amount"] = 620000m,
        };
        change?.Invoke(line);
        return new JsonObject
        {
            ["header"] = new JsonObject { ["supplierId"] = supplier ?? _supplier, ["supplierBillNo"] = no ?? "B-1", ["supplierBillDate"] = date ?? "2026-04-02" },
            ["lines"] = new JsonObject { ["add"] = new JsonArray(line) },
            ["totals"] = new JsonObject { ["gstAmount"] = 18600m, ["roundOff"] = roundOff, ["totalAmount"] = total },
        };
    }

    private Task<HttpResponseMessage> SaveAsync(JsonObject bill, string? token = null, Guid? key = null)
    {
        bill["saveKey"] = (key ?? Guid.NewGuid()).ToString();
        return _http.SendJsonAsync(Url, bill, token ?? _manager);
    }

    private async Task<(long Bill, long Line)> StoredAsync(string? no = null, int pieces = 10, Action<JsonObject>? change = null)
    {
        var detail = (await DataAsync(await SaveAsync(Bill(no, pieces: pieces, change: change))))["detail"]!;
        return (Id(detail["bill"]!), Id(detail["lines"]![0]!));
    }

    /// <summary>A new piece of a line, or an edit of <paramref name="edit"/>.</summary>
    private Task<HttpResponseMessage> TagAsync(long? line, decimal gross, decimal? cost = null, JsonNode? edit = null, long? purity = null, string? token = null) =>
        _http.SendJsonAsync("/api/stock/tags/save", new
        {
            header = new
            {
                id = (long?)edit?["id"], rowVersion = (int?)edit?["rowVersion"], categoryId = _category, purityId = purity ?? _purity, grossWt = gross,
                makingType = "FIXED", makingValue = 100m, costAmount = cost, purchaseLineId = line,
            },
        }, token ?? _manager);

    private Task<HttpResponseMessage> CancelAsync(long bill, string reason, string? token = null) => _http.SendJsonAsync($"{Url}/{bill}/cancel", new { reason }, token ?? _manager);
    private Task<HttpResponseMessage> CloseAsync(long line, string reason, string? token = null) => _http.SendJsonAsync($"{Url}/lines/{line}/close", new { reason }, token ?? _manager);
    private async Task<JsonNode> DetailAsync(long bill) => await DataAsync(await _http.SendJsonAsync($"{Url}/{bill}", null, _manager, HttpMethod.Get));
    private async Task<JsonNode> ListAsync(string show) => await DataAsync(await _http.SendJsonAsync($"{Url}/list", new { show }, _manager));
    private async Task<JsonNode> AccountAsync(string? token = null) => await DataAsync(await _http.SendJsonAsync($"{Url}/accounts/{_supplier}", null, token ?? _manager, HttpMethod.Get));

    private static async Task<Common.Models.ApiMessage> RefusedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.NotEqual(message.Code, message.Text); // it has a seeded text
        return message;
    }

    private async Task DbRefusesAsync(string state, string sql, long line, bool owner)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = Client.UserId }, tx);
        var error = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { line }, tx));
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }
}
