using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>Every place that reads a tag's status or a movement's kind, for a piece that went back to its supplier.</summary>
public sealed partial class SupplierReturnTests
{
    private const string Counts = "/api/stock/counts";

    private Task<string> TagNoAsync(long tag) => ScalarAsync<string>("SELECT tag_no FROM inventory.tag WHERE id = @tag", new { tag });
    private async Task<JsonNode> ShopAsync(string url, object? body, HttpMethod? method = null) => await DataAsync(await _shop.SendJsonAsync(url, body, _manager, method));
    private async Task<JsonNode> ScanAsync(long count, long tag) =>
        await ShopAsync($"{Counts}/{count}/scans", new { scanKey = Guid.NewGuid(), code = await TagNoAsync(tag), typed = false, waitedMs = 0 });
    private async Task<Dictionary<string, JsonNode>> CountedAsync(long count) =>
        (await ShopAsync($"{Counts}/{count}/pieces", new { page = new { index = 0, size = 100 } })).AsArray().ToDictionary(r => (string)r!["code"]!, r => r!);

    /// <summary>The four cases of the plan's table, first live, then as the closed count stores them.</summary>
    [Fact]
    public async Task A_piece_that_goes_back_while_a_count_is_open_has_left_and_is_never_missing()
    {
        long unseen = await TagAsync(null, 5m, supplier: _supplier), seen = await TagAsync(null, 5m, supplier: _supplier), later = await TagAsync(null, 5m, supplier: _supplier),
            undone = await TagAsync(null, 5m, supplier: _supplier), missing = await TagAsync(null, 5m, supplier: _supplier), gone = await TagAsync(null, 5m, supplier: _supplier),
            again = await TagAsync(null, 5m, supplier: _supplier);
        await ReturnAsync(Piece(gone, 5m, 100m, 0m)); // before the count: no part of it
        var count = (long)(await ShopAsync($"{Counts}/start", new { }))["head"]!["id"]!;
        await ScanAsync(count, seen);
        var sent = await ReturnAsync(Piece(unseen, 5m, 100m, 0m), Piece(seen, 5m, 100m, 0m), Piece(later, 5m, 100m, 0m));
        var scanned = await ScanAsync(count, later); // back on the shelf, or never handed over
        Assert.Equal(("SENT_BACK", (string)sent["returnNo"]!), ((string)scanned["answer"]!, (string?)scanned["billNo"]));
        await TakeBackAsync(await ReturnAsync(Piece(undone, 5m, 100m, 0m), Piece(again, 5m, 100m, 0m)));
        await ScanAsync(count, again);

        async Task CheckAsync()
        {
            var rows = await CountedAsync(count);
            async Task<(string, string?, string?)> OfAsync(long tag) =>
                rows.TryGetValue(await TagNoAsync(tag), out var r) ? ((string)r["outcome"]!, (string?)r["why"], (string?)r["movementBillNo"]) : ("-", null, null);
            Assert.Equal(("LEFT", "SENT_BACK", (string)sent["returnNo"]!), await OfAsync(unseen));
            Assert.Equal(("LEFT", "SENT_BACK", (string)sent["returnNo"]!), await OfAsync(seen));
            Assert.Equal(("UNEXPECTED", "SENT_BACK", (string)sent["returnNo"]!), await OfAsync(later));
            Assert.Equal(("TO_CHECK", "BACK_VOID"), ((await OfAsync(undone)).Item1, (await OfAsync(undone)).Item2));
            Assert.Equal("FOUND", (await OfAsync(again)).Item1);
            Assert.Equal("MISSING", (await OfAsync(missing)).Item1);
            Assert.Equal("-", (await OfAsync(gone)).Item1);
        }
        await CheckAsync();
        await ShopAsync($"{Counts}/{count}/close", new { reason = "One is missing" });
        await CheckAsync();
        await TakeBackAsync(sent); // later moves never change a closed count
        await CheckAsync();
    }

    [Fact]
    public async Task Everywhere_else_a_returned_piece_is_out_of_stock_and_says_where_it_is()
    {
        var huid = Huid("A");
        long tag = await TagAsync(null, 5m, huid, supplier: _supplier), other = await TagAsync(null, 5m, supplier: _supplier);
        var offered = JsonSerializer.SerializeToNode(new { lines = new[] { tag, other }.Select(t => new { tagId = t, tagRowVersion = 1 }) }, JsonSerializerOptions.Web)!;
        offered["shown"] = (await OkAsync("calculate", offered))["bill"]!["totals"]!.DeepClone();
        offered["saveKey"] = Guid.NewGuid().ToString();
        var estimate = (await DataAsync(await _shop.SendJsonAsync("/api/sales/estimates/save", offered, _token)))["estimate"]!;
        var held = await HoldAsync(tag); // a bill put aside at the counter
        var sent = await ReturnAsync(Piece(tag, 5m, 100m, 0m));

        var start = await ShopAsync($"/api/sales/estimates/{Id(estimate)}/for-bill", null, HttpMethod.Get);
        Assert.Equal((await TagNoAsync(tag), "SENT_BACK"), ((string)Assert.Single(start["leftOut"]!.AsArray())!["tagNo"]!, (string)start["leftOut"]![0]!["reason"]!));
        Assert.Single(start["lines"]!.AsArray());
        await RefusedAsync(await PostAsync(held), Clash, "TAG_NOT_AVAILABLE");
        // Not printed again, not transferred, removed or edited.
        var version = await ScalarAsync<int>("SELECT row_version FROM inventory.tag WHERE id = @tag", new { tag });
        await RefusedAsync(await _shop.SendJsonAsync($"/api/stock/tags/{tag}/transfer", new { rowVersion = version, toBranchId = Client.OtherBranchId }, _manager), Clash, "TAG_NOT_EDITABLE");
        await RefusedAsync(await _shop.SendJsonAsync($"/api/stock/tags/{tag}/remove", new { rowVersion = version, reason = "Melted" }, _manager), Clash, "TAG_NOT_EDITABLE");
        var printed = await _shop.SendJsonAsync("/api/stock/labels/print", new { items = new[] { new { tagId = tag, printedBefore = 0 } } }, _manager);
        Assert.False(printed.IsSuccessStatusCode);

        // The tag's own page names the return; the stock list has it under its status only.
        var page = await ShopAsync($"/api/stock/tags/{tag}", null, HttpMethod.Get);
        var move = page["movements"]!.AsArray().Single(m => (string)m!["movementType"]! == "SENT_BACK")!;
        Assert.Equal((string)sent["returnNo"]!, (string?)move["refDocNo"]);
        async Task<int> ListedAsync(string status) =>
            (await ShopAsync("/api/stock/tags/list", new { filters = new { categoryId = new { op = "eq", value = _category }, status = new { op = "eq", value = status } } })).ToJsonString().Split($"\"id\":{tag},").Length - 1;
        Assert.Equal((0, 1), (await ListedAsync("IN_STOCK"), await ListedAsync("SENT_BACK")));

        // The same hallmarked piece may be bought again: the old tag stays where it went.
        var bought = await TagAsync(null, 5m, huid, supplier: _supplier);
        Assert.Equal(("SENT_BACK", "IN_STOCK"), (await StatusAsync(tag), await StatusAsync(bought)));
    }
}
