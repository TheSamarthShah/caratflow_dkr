using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Tests.Infrastructure;

namespace CaratFlow.Api.Tests;

/// <summary>Returns through the API: shares that never drift, less money, claims, pieces without a bill, taking back, the bill's page.</summary>
public sealed partial class SupplierReturnTests
{
    private const string Returns = $"{Url}/returns";
    private const HttpStatusCode Bad = HttpStatusCode.UnprocessableEntity, Clash = HttpStatusCode.Conflict;

    /// <summary>One line of a return as the screen builds it. Amounts left out: the share.</summary>
    private sealed record Row(string Kind, long? TagId = null, long? BillLineId = null, int? Pieces = null, decimal? GrossWt = null, decimal? StoneWt = null,
        decimal? GoodsAmount = null, decimal? GstAmount = null, string? Reason = null, int? RowVersion = null, decimal? ShareGoods = null, decimal? ShareGst = null);

    private static Row Piece(long tag, decimal gross, decimal? goods = null, decimal? gst = null, string? reason = null, int version = 1) =>
        new("TAG", tag, GrossWt: gross, GoodsAmount: goods, GstAmount: gst, Reason: reason, RowVersion: version);
    private static Row Loose(long line, int pieces, decimal? gross, string? reason = null, decimal? goods = null) => new("UNTAGGED", BillLineId: line, Pieces: pieces, GrossWt: gross, Reason: reason, GoodsAmount: goods);
    private static Row Missing(long line, int pieces, string? reason = "Not in the parcel", decimal? gross = null) => new("MISSING", BillLineId: line, Pieces: pieces, GrossWt: gross, Reason: reason);

    private async Task<JsonNode> PreviewAsync(Row[] rows, long? supplier = null) =>
        await DataAsync(await _shop.SendJsonAsync($"{Returns}/preview", new { supplierId = supplier ?? _supplier, lines = rows }, _manager));

    /// <summary>The preview's figures put into the lines, as the screen does before a save.</summary>
    private async Task<Row[]> FilledAsync(Row[] rows, long? supplier = null)
    {
        var figures = (await PreviewAsync(rows, supplier))["lines"]!.AsArray();
        return rows.Select((r, i) => r with
        {
            GoodsAmount = r.GoodsAmount ?? (decimal?)figures[i]!["goodsAmount"], GstAmount = r.GstAmount ?? (decimal?)figures[i]!["gstAmount"],
            ShareGoods = (decimal?)figures[i]!["shareGoods"], ShareGst = (decimal?)figures[i]!["shareGst"],
        }).ToArray();
    }

    private Task<HttpResponseMessage> SendReturnAsync(Row[] filled, Guid? key = null, long? supplier = null, string? token = null, string? note = null) =>
        _shop.SendJsonAsync(Returns, new { saveKey = key ?? Guid.NewGuid(), supplierId = supplier ?? _supplier, note, lines = filled }, token ?? _manager);

    private async Task<JsonNode> ReturnAsync(params Row[] rows) => (await DataAsync(await SendReturnAsync(await FilledAsync(rows))))["return"]!;
    private Task<HttpResponseMessage> SendTakeBackAsync(long id, Guid? key = null, string note = "Wrong pieces", string? token = null) =>
        _shop.SendJsonAsync($"{Returns}/{id}/take-back", new { saveKey = key ?? Guid.NewGuid(), note }, token ?? _manager);
    private async Task<JsonNode> TakeBackAsync(JsonNode r) => (await DataAsync(await SendTakeBackAsync(Id(r))))["return"]!;
    private async Task<JsonNode> BillPageAsync(long bill) => await DataAsync(await _shop.SendJsonAsync($"{Url}/{bill}", null, _manager, HttpMethod.Get));
    private Task<HttpResponseMessage> CancelBillAsync(long bill) => _shop.SendJsonAsync($"{Url}/{bill}/cancel", new { reason = "Typed wrong" }, _manager);
    private Task<HttpResponseMessage> CloseLineAsync(long line) => _shop.SendJsonAsync($"{Url}/lines/{line}/close", new { reason = "Lost" }, _manager);
    private Task<decimal> BalanceAsync(long? supplier = null) =>
        ScalarAsync<decimal>("SELECT COALESCE(sum(amount), 0) FROM purchase.account_entry WHERE supplier_id = @s", new { s = supplier ?? _supplier });

    private static async Task RefusedFieldAsync(HttpResponseMessage response, string code, string field) =>
        Assert.Contains((await RefusedAsync(response, Bad, code)), m => m.Code == code && m.Field == field);

    [Fact]
    public async Task All_pieces_back_give_the_goods_and_the_gst_on_the_goods_to_the_paisa()
    {
        // The plan's bill with ₹500 hallmarking: GST ₹3,314.97 on the paper, of which ₹3,299.97 is on the goods and ₹15 stays owed.
        var (bill, tags) = await BillRAsync(other: 500m);
        Assert.Equal(3314.97m, await ScalarAsync<decimal>("SELECT gst_amount FROM purchase.bill WHERE id = @Id", new { bill.Id }));
        decimal goods = 0, gst = 0;
        foreach (var (tag, wt) in new[] { (tags[2], 7.777m), (tags[0], 4.120m), (tags[1], 5.350m) })
        {
            var r = await ReturnAsync(Piece(tag, wt));
            (goods, gst) = (goods + Dec(r, "goodsAmount"), gst + Dec(r, "gstAmount"));
        }
        Assert.Equal((109999.00m, 3299.97m), (goods, gst));
        Assert.Equal(515m, await BalanceAsync()); // hallmarking and its GST are still owed
    }

    [Fact]
    public async Task In_random_order_with_takings_back_nothing_drifts()
    {
        var random = new Random(20270610);
        for (var round = 0; round < 6; round++)
        {
            var supplier = await NewSupplierAsync();
            var shape = Enumerable.Range(0, random.Next(1, 4)).Select(_ => (Pieces: random.Next(1, 5), Net: random.Next(3000, 40000) / 1000m, Amount: random.Next(100_000, 9_999_999) / 100m)).ToArray();
            var other = random.Next(3) == 0 ? 0m : random.Next(1, 90_000) / 100m;
            var bill = await BillAsync(shape, other, supplier: supplier);
            var todo = new List<Row>();
            for (var i = 0; i < shape.Length; i++)
            {
                var each = Math.Floor(shape[i].Net * 1000 / shape[i].Pieces) / 1000;
                for (var p = 0; p < shape[i].Pieces; p++)
                {
                    var wt = p == shape[i].Pieces - 1 ? shape[i].Net - each * (shape[i].Pieces - 1) : each;
                    // Half of the pieces get a tag first, the others go back as they came.
                    if (random.Next(2) == 0) todo.Add(Piece(await TagAsync(bill.Lines[i], wt), wt)); else todo.Add(Loose(bill.Lines[i], 1, wt));
                }
            }
            while (todo.Count > 0)
            {
                var row = todo[random.Next(todo.Count)];
                var sent = await DataAsync(await SendReturnAsync(await FilledAsync([row], supplier), supplier: supplier));
                if (random.Next(3) == 0) await TakeBackAsync(sent["return"]!);
                else todo.Remove(row);
                // A tag's row version moved with its status.
                for (var i = 0; i < todo.Count; i++)
                    if (todo[i].TagId is { } tag) todo[i] = todo[i] with { RowVersion = await ScalarAsync<int>("SELECT row_version FROM inventory.tag WHERE id = @tag", new { tag }) };
            }
            var (goods, tax) = (shape.Sum(s => s.Amount), await ScalarAsync<decimal>("SELECT gst_amount FROM purchase.bill WHERE id = @Id", new { bill.Id }));
            var expected = Math.Round(tax * goods / (goods + other), 2, MidpointRounding.AwayFromZero);
            var total = await ScalarAsync<decimal>("SELECT total_amount FROM purchase.bill WHERE id = @Id", new { bill.Id });
            Assert.Equal(total - goods - expected, await BalanceAsync(supplier));
        }
    }

    [Fact]
    public async Task The_supplier_may_give_less_with_a_reason_and_never_more()
    {
        var (_, tags) = await BillRAsync();
        // ₹26,276.79 and ₹788.30 are the share; for ₹25,000 at most 788.30 × 25,000 / 26,276.79 = ₹750.00.
        var low = await PreviewAsync([Piece(tags[0], 4.120m, 25000m)]);
        Assert.Equal((26276.79m, 788.30m, 750.00m, 750.00m), (Dec(low["lines"]![0]!, "shareGoods"), Dec(low["lines"]![0]!, "shareGst"), Dec(low["lines"]![0]!, "mostGst"), Dec(low["lines"]![0]!, "gstAmount")));
        Assert.Equal((25750m, 1315.09m), (Dec(low, "totalAmount"), Dec(low, "loss")));
        Assert.Equal(["SUPPLIER_RETURN_REASON"], low["problems"]!.AsArray().Select(p => (string)p!["messageCode"]!));

        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(tags[0], 4.120m, 25000m)])), "SUPPLIER_RETURN_REASON", "lines[0].reason");
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(tags[0], 4.120m, 26276.80m, 788.30m, "x")])), "RETURN_ABOVE_SHARE", "lines[0].goodsAmount");
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(tags[0], 4.120m, 25000m, 750.01m, "x")])), "RETURN_ABOVE_SHARE", "lines[0].gstAmount");
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(tags[0], 4.1205m)])), "TOO_MANY_DECIMALS", "lines[0].grossWt");
        var first = await ReturnAsync(Piece(tags[0], 4.120m, 25000m, 700m, "Melting charge"));
        Assert.Equal((25700m, 1365.09m), (Dec(first, "totalAmount"), Dec(first, "loss")));

        // "GST already given" is the full share of the first piece, not the ₹700: else the next piece would get what was refused.
        await ReturnAsync(Piece(tags[1], 5.350m));
        await ReturnAsync(Piece(tags[2], 7.777m));
        Assert.Equal((109999.00m, 3299.97m), (await ScalarAsync<decimal>("SELECT sum(share_goods) FROM purchase.goods_return_line WHERE tag_id = ANY(@tags)", new { tags }),
            await ScalarAsync<decimal>("SELECT sum(share_gst) FROM purchase.goods_return_line WHERE tag_id = ANY(@tags)", new { tags })));
        Assert.Equal(1365.09m, await BalanceAsync()); // exactly the loss is still owed
    }

    [Fact]
    public async Task A_weight_off_the_scales_that_differs_needs_a_reason_and_both_stay_on_the_paper()
    {
        var (_, tags) = await BillRAsync();
        Assert.Null((await PreviewAsync([Piece(tags[0], 4.120m) with { GrossWt = null }]))["lines"]![0]!["expectedGrossWt"]); // blind: the scales first
        Assert.Empty((await PreviewAsync([Piece(tags[0], 4.130m)]))["problems"]!.AsArray());                                 // 0.010 g is what scales do
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(tags[0], 3.900m)])), "SUPPLIER_RETURN_REASON", "lines[0].reason");
        var r = await ReturnAsync(Piece(tags[0], 3.900m, reason: "Stone fell out"));
        var line = r["lines"]![0]!;
        Assert.Equal((3.900m, 4.120m, true, 3.900m), (Dec(line, "grossWt"), Dec(line, "expectedGrossWt"), (bool)line["weightDiffers"]!, Dec(r, "grossWt")));
    }

    [Fact]
    public async Task An_untagged_tray_goes_back_and_the_bill_page_explains_every_piece()
    {
        var bill = await BillAsync([(10, 52.350m, 330000m)]);
        var line = bill.Lines[0];
        var tag = await TagAsync(line, 5m);
        await ReturnAsync(Loose(line, 4, 21m));                     // 21 of 52.35 g
        await ReturnAsync(Missing(line, 1, gross: 5.2m));            // the tenth ring
        await ReturnAsync(Piece(tag, 5m));
        await DataAsync(await SendTagAsync(line, 5.100m));
        await DataAsync(await CloseLineAsync(line));
        await ReturnAsync(Loose(line, 1, 5.3m));                    // one of the closed pieces turned up and goes back
        var page = await BillPageAsync(bill.Id);
        Assert.Equal((10, 1, 2, 7), ((int)page["bill"]!["pieces"]!, (int)page["bill"]!["taggedPieces"]!, (int)page["bill"]!["closedPieces"]!, (int)page["bill"]!["returnedPieces"]!));
        var l = page["lines"]![0]!;
        Assert.Equal((1, 5.100m, 2, 7, 36.500m), ((int)l["taggedPieces"]!, Dec(l, "taggedNetWt"), (int)l["closedPieces"]!, (int)l["returnedPieces"]!, Dec(l, "returnedNetWt")));
        Assert.Equal(4, page["returns"]!.AsArray().Count);
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Loose(line, 3, 10m)])), "SUPPLIER_RETURN_NO_PIECES", "lines[0].pieces");
        // The last two pieces: the weight that is left is expected, and the share is the rest of the line, whatever the scales say.
        var last = await ReturnAsync(Loose(line, 2, 10.75m));
        Assert.Equal(10.750m, Dec(last["lines"]![0]!, "expectedGrossWt"));
        Assert.Equal(330000m - await ScalarAsync<decimal>("SELECT cost_amount FROM inventory.tag WHERE purchase_line_id = @line AND status = 'IN_STOCK'", new { line }),
            await ScalarAsync<decimal>("SELECT sum(share_goods) FROM purchase.goods_return_line WHERE bill_id = @Id", new { bill.Id }));
    }

    [Fact]
    public async Task Pieces_that_never_came_are_claimed_without_a_movement()
    {
        var bill = await BillAsync([(3, 30m, 90000m)]);
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Missing(bill.Lines[0], 1, reason: null, gross: 10m)])), "SUPPLIER_RETURN_REASON", "lines[0].reason");
        var r = await ReturnAsync(Missing(bill.Lines[0], 1, gross: 10m));
        Assert.Equal((0, 1, 0m, 30900m), ((int)r["pieces"]!, (int)r["missingPieces"]!, Dec(r, "grossWt"), Dec(r, "totalAmount")));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM inventory.stock_movement WHERE ref_doc_type = 'purchase.goods_return' AND ref_doc_id = @id", new { id = Id(r) }));
        // Claimed pieces can't be tagged after all; taken back, they can.
        await DataAsync(await SendTagAsync(bill.Lines[0], 10m));
        await DataAsync(await SendTagAsync(bill.Lines[0], 10m));
        Assert.Equal(Clash, (await SendTagAsync(bill.Lines[0], 10m)).StatusCode);
        await TakeBackAsync(r);
        await DataAsync(await SendTagAsync(bill.Lines[0], 10m));
        Assert.Equal(90000m, await ScalarAsync<decimal>("SELECT sum(cost_amount) FROM inventory.tag WHERE purchase_line_id = @l", new { l = bill.Lines[0] }));
    }

    [Fact]
    public async Task A_piece_without_a_bill_has_typed_amounts()
    {
        var (own, none) = (await TagAsync(null, 5m, cost: 30000m, supplier: _supplier), await TagAsync(null, 6m, supplier: _supplier));
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(own, 5m, 30000m)])), "FIELD_REQUIRED", "lines[0].gstAmount");
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(own, 5m, 0m, 0m)])), "RETURN_NOTHING", "lines");
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(own, 5m, 100m, 101m)])), "VALUE_TOO_LARGE", "lines[0].gstAmount");
        var r = await ReturnAsync(Piece(own, 5m, 31000m, 930m), Piece(none, 6m, 36000m, 0m));
        Assert.Equal((67930m, 0m), (Dec(r, "totalAmount"), Dec(r, "loss")));
        Assert.Equal(-67930m, await BalanceAsync());

        var plain = await NewSupplierAsync(gstin: false);
        var tag = await TagAsync(null, 5m, supplier: plain);
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(tag, 5m, 100m, 3m)], plain), supplier: plain), "PURCHASE_GST_NO_GSTIN", "lines[0].gstAmount");
        await DataAsync(await SendReturnAsync(await FilledAsync([Piece(tag, 5m, 100m, 0m)], plain), supplier: plain));
    }

    [Fact]
    public async Task A_scanned_piece_that_cannot_go_back_says_why()
    {
        var (_, tags) = await BillRAsync();
        Task<HttpResponseMessage> ScanAsync(string? no, long? supplier = null) => _shop.SendJsonAsync($"{Returns}/tag", new { tagNo = no, supplierId = supplier }, _manager);
        Task<string> NoAsync(long tag) => ScalarAsync<string>("SELECT tag_no FROM inventory.tag WHERE id = @tag", new { tag });
        var no = await NoAsync(tags[0]);
        var piece = await DataAsync(await ScanAsync($" {no.ToLowerInvariant()} "));
        Assert.Equal((tags[0], _supplier), ((long)piece["tagId"]!, (long)piece["supplierId"]!));
        Assert.DoesNotContain("Wt", piece.ToJsonString()); // the scales are asked first
        await RefusedFieldAsync(await ScanAsync("NOPE00001"), "RETURN_TAG_UNKNOWN", "tagNo");
        await RefusedFieldAsync(await ScanAsync(null), "FIELD_REQUIRED", "tagNo");
        await RefusedFieldAsync(await ScanAsync(no, await NewSupplierAsync()), "RETURN_TAG_OTHER_SUPPLIER", "tagNo");
        await RefusedFieldAsync(await ScanAsync(await NoAsync(await TagAsync(null, 3m))), "RETURN_TAG_NO_SUPPLIER", "tagNo");
        await DataAsync(await _shop.SendJsonAsync($"/api/stock/tags/{tags[1]}/remove", new { rowVersion = 1, reason = "Damaged" }, _manager));
        await RefusedFieldAsync(await ScanAsync(await NoAsync(tags[1])), "RETURN_TAG_REMOVED", "tagNo");
        await SellAsync(tags[2]);
        await RefusedFieldAsync(await ScanAsync(await NoAsync(tags[2])), "RETURN_TAG_SOLD", "tagNo");
        await RefusedFieldAsync(await SendReturnAsync(await FilledAsync([Piece(tags[2], 7.777m, version: 2)])), "RETURN_TAG_SOLD", "lines[0].tagId");
        var r = await ReturnAsync(Piece(tags[0], 4.120m));
        Assert.Contains((string)r["returnNo"]!, (await RefusedAsync(await ScanAsync(no), Bad, "RETURN_TAG_SENT_BACK"))[0].Text);
    }

    [Fact]
    public async Task Another_branch_returns_only_what_it_bought()
    {
        var (bill, tags) = await BillRAsync();
        var other = await NewBranchAsync($"RB{_suffix}", "24", NewPrefix());
        var there = await SignInAsync(RoleLogins.Manager, other);
        Assert.Equal(HttpStatusCode.NotFound, (await _shop.SendJsonAsync($"{Url}/{bill.Id}", null, there, HttpMethod.Get)).StatusCode);
        await DataAsync(await _shop.SendJsonAsync($"/api/stock/tags/{tags[0]}/transfer", new { rowVersion = 1, toBranchId = other }, _manager));
        // The piece is there, its bill is here: it must come home first, because the account of the bill's branch goes down.
        await RefusedFieldAsync(await _shop.SendJsonAsync($"{Returns}/tag", new { tagNo = await ScalarAsync<string>("SELECT tag_no FROM inventory.tag WHERE id = @t", new { t = tags[0] }) }, there),
            "RETURN_TAG_OTHER_BRANCH_BILL", "tagNo");
        await RefusedFieldAsync(await SendReturnAsync([Piece(tags[0], 4.12m, 1m, 0m)]), "RETURN_TAG_UNKNOWN", "lines[0].tagId");
        Assert.Equal(Bad, (await SendReturnAsync([Loose(bill.Lines[0], 1, 1m)], token: there)).StatusCode);
        var r = await ReturnAsync(Piece(tags[1], 5.350m));
        Assert.Equal(HttpStatusCode.NotFound, (await _shop.SendJsonAsync($"{Returns}/{Id(r)}", null, there, HttpMethod.Get)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _shop.SendJsonAsync($"{Returns}/{Id(r)}/print", null, there)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendTakeBackAsync(Id(r), token: there)).StatusCode);
    }

    [Fact]
    public async Task A_return_taken_back_leaves_everything_as_before()
    {
        var (bill, tags) = await BillRAsync(huid: Huid("A"));
        var before = await BalanceAsync();
        var r = await ReturnAsync(Piece(tags[0], 4.120m), Piece(tags[1], 5.350m));
        Assert.Equal(0, await ScalarAsync<int>("SELECT count(*)::int FROM inventory.tag_huid WHERE tag_id = @t AND in_stock", new { t = tags[0] })); // may be bought again
        await RefusedAsync(await SendTakeBackAsync(Id(r), note: " "), Bad, "FIELD_REQUIRED");
        var key = Guid.NewGuid();
        var back = await DataAsync(await SendTakeBackAsync(Id(r), key));
        Assert.True((bool)(await DataAsync(await SendTakeBackAsync(Id(r), key)))["alreadySaved"]!);
        await RefusedAsync(await SendTakeBackAsync(Id(r)), Clash, "SUPPLIER_ALREADY_CORRECTED");
        await RefusedAsync(await SendTakeBackAsync(Id(back["return"]!)), Clash, "SUPPLIER_RETURN_INVALID"); // a taking back stays
        Assert.Equal((before, "IN_STOCK", "IN_STOCK"), (await BalanceAsync(), await StatusAsync(tags[0]), await StatusAsync(tags[1])));
        Assert.Equal(["ENTRY", "SENT_BACK", "BACK_VOID"], await MovementsAsync(tags[0]));
        Assert.Equal((string)back["return"]!["returnNo"]!, (string)(await BillPageAsync(bill.Id))["returns"]![0]!["takenBackWith"]!);

        // The same shares again, and this time the HUID came in under another tag before it is taken back.
        var again = await ReturnAsync(Piece(tags[0], 4.120m, version: 3));
        Assert.Equal((26276.79m, 788.30m), (Dec(again, "goodsAmount"), Dec(again, "gstAmount")));
        var twin = await TagAsync(null, 4.120m, Huid("A"));
        var message = (await RefusedAsync(await SendTakeBackAsync(Id(again)), Clash, "RETURN_HUID_IN_STOCK"))[0].Text;
        Assert.Contains(await ScalarAsync<string>("SELECT tag_no FROM inventory.tag WHERE id = @twin", new { twin }), message);
        Assert.Equal("SENT_BACK", await StatusAsync(tags[0]));
    }

    /// <summary>Change 2 of the plan's approval: cancel, close and tag count what went back, and stop counting it once taken back.</summary>
    [Fact]
    public async Task Cancel_close_and_tag_know_what_went_back()
    {
        var bill = await BillAsync([(3, 30m, 90000m)]);
        var line = bill.Lines[0];
        var r = await ReturnAsync(Loose(line, 1, 10m));
        await RefusedAsync(await CancelBillAsync(bill.Id), Clash, "PURCHASE_HAS_RETURNS"); // it would be credited twice
        var left = await DataAsync(await _shop.SendJsonAsync($"{Url}/lines/{line}", null, _manager, HttpMethod.Get));
        Assert.Equal((2, 20m), ((int)left["piecesLeft"]!, Dec(left, "netWtLeft")));
        await TakeBackAsync(r);
        await DataAsync(await CancelBillAsync(bill.Id));
        await RefusedFieldAsync(await SendReturnAsync([Loose(line, 1, 10m, goods: 1m)]), "VALIDATION_ERROR", "lines[0].billLineId"); // of a cancelled bill
        Assert.Equal(0m, await BalanceAsync());

        // Tag: the last piece takes the rest of the PRICE after what went back, and not a gram more than is left.
        var (second, _) = (await BillAsync([(3, 17.247m, 109999m)]), 0);
        await ReturnAsync(Loose(second.Lines[0], 1, 4.120m));
        await TagAsync(second.Lines[0], 5.350m);
        Assert.Equal(Bad, (await SendTagAsync(second.Lines[0], 7.900m)).StatusCode);
        var last = await TagAsync(second.Lines[0], 7.777m);
        Assert.Equal(109999m - 26276.79m, await ScalarAsync<decimal>("SELECT sum(cost_amount) FROM inventory.tag WHERE purchase_line_id = @l", new { l = second.Lines[0] }));
        await RefusedAsync(await CloseLineAsync(second.Lines[0]), Clash, "PURCHASE_LINE_CLOSED"); // every piece is explained
        Assert.Equal("IN_STOCK", await StatusAsync(last));

        // Close: only what is left.
        var third = await BillAsync([(5, 50m, 100000m)]);
        await ReturnAsync(Loose(third.Lines[0], 2, 20m));
        await DataAsync(await CloseLineAsync(third.Lines[0]));
        Assert.Equal((3, 30m), (await ScalarAsync<int>("SELECT left_pieces FROM purchase.line_close WHERE line_id = @l", new { l = third.Lines[0] }),
            await ScalarAsync<decimal>("SELECT left_net_wt FROM purchase.line_close WHERE line_id = @l", new { l = third.Lines[0] })));
    }

    [Fact]
    public async Task A_lost_answer_is_repeated_and_the_paper_is_counted()
    {
        var (_, tags) = await BillRAsync();
        var (key, rows) = (Guid.NewGuid(), await FilledAsync([Piece(tags[0], 4.120m)]));
        var first = await DataAsync(await SendReturnAsync(rows, key));
        var again = await DataAsync(await SendReturnAsync(rows, key));
        Assert.Equal((false, true, false, Id(first["return"]!)), ((bool)first["alreadySaved"]!, (bool)again["alreadySaved"]!, (bool)again["different"]!, Id(again["return"]!)));
        Assert.True((bool)(await DataAsync(await SendReturnAsync(await FilledAsync([Piece(tags[1], 5.350m)]), key)))["different"]!);
        Assert.Equal("IN_STOCK", await StatusAsync(tags[1]));
        foreach (var copy in new[] { 1, 2 })
            Assert.Equal(copy, (int)(await DataAsync(await _shop.SendJsonAsync($"{Returns}/{Id(first["return"]!)}/print", null, _manager)))["copyNo"]!);
    }

    [Fact]
    public async Task The_number_and_the_day_are_indian()
    {
        var bill = await BillAsync([(4, 40m, 40000m)]);
        // 31 March 2028, 23:59 in India is still 2027-28; 20:00 UTC is 01:30 of the next Indian day.
        _clock.SetUtcNow(new DateTimeOffset(2028, 3, 31, 18, 29, 0, TimeSpan.Zero));
        var last = await ReturnAsync(Loose(bill.Lines[0], 1, 10m));
        _clock.SetUtcNow(new DateTimeOffset(2028, 3, 31, 20, 0, 0, TimeSpan.Zero));
        var next = await ReturnAsync(Loose(bill.Lines[0], 1, 10m));
        Assert.Equal(($"{_prefix}/G2728/000001", "2028-03-31", $"{_prefix}/G2829/000001", "2028-04-01"),
            ((string)last["returnNo"]!, (string)last["day"]!, (string)next["returnNo"]!, (string)next["day"]!));
        Assert.Equal((string)next["day"]!, await ScalarAsync<string>("SELECT business_day::text FROM purchase.account_entry WHERE return_id = @id", new { id = Id(next) }));
    }

    private string Huid(string start) => $"{start}{_suffix[..5]}";

    private async Task<string[]> MovementsAsync(long tag) =>
        (await ScalarAsync<string>("SELECT string_agg(movement_type, ',' ORDER BY id) FROM inventory.stock_movement WHERE tag_id = @tag", new { tag })).Split(',');

    /// <summary>Priced, held (paid by card) and posted by the cashier.</summary>
    private async Task<JsonNode> SellAsync(long tag) => await DataAsync(await PostAsync(await HoldAsync(tag)));

    private async Task<JsonNode> HoldAsync(long tag)
    {
        var version = await ScalarAsync<int>("SELECT row_version FROM inventory.tag WHERE id = @tag", new { tag });
        var body = JsonSerializer.SerializeToNode(new { lines = new[] { new { tagId = tag, tagRowVersion = version } } }, JsonSerializerOptions.Web)!;
        body["payments"] = JsonSerializer.SerializeToNode(new[] { new { mode = "CARD", amount = (decimal)(await OkAsync("calculate", body))["bill"]!["totals"]!["netPayable"]! } });
        return (await OkAsync("save", body))["bill"]!;
    }

    private Task<HttpResponseMessage> PostAsync(JsonNode held) => _http.SendJsonAsync($"{Base}/{Id(held)}/post", new { rowVersion = (int)held["rowVersion"]! }, _token);
}
