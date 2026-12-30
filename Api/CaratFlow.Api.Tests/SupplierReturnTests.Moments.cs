using System.Net;
using CaratFlow.Api.Tests.Infrastructure;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Two people at the same moment. Each pair starts together a few times; whoever comes first, the end is one of the allowed ones, nobody
/// waits in a circle (a deadlock is a 500 or a 503 here) and the account still adds up.
/// </summary>
public sealed partial class SupplierReturnTests
{
    private static void NoCircle(params HttpResponseMessage[] answers) =>
        Assert.All(answers, a => Assert.True((int)a.StatusCode < 500, $"{(int)a.StatusCode} {a.Content.ReadAsStringAsync().Result}"));

    private async Task<(HttpResponseMessage Return, HttpResponseMessage Other)> TogetherAsync(Task<HttpResponseMessage> back, Task<HttpResponseMessage> other)
    {
        await Task.WhenAll(back, other);
        NoCircle(await back, await other);
        return (await back, await other);
    }

    [Fact]
    public async Task Two_people_return_one_piece_once()
    {
        var (_, tags) = await BillRAsync();
        var one = await FilledAsync([Piece(tags[0], 4.120m), Piece(tags[1], 5.350m)]);
        var two = await FilledAsync([Piece(tags[1], 5.350m), Piece(tags[0], 4.120m)]); // the other way round: still no circle
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => SendReturnAsync(i % 2 == 0 ? one : two, token: i % 3 == 0 ? _owner : _manager)));
        NoCircle(answers);
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1, await ScalarAsync<int>("SELECT count(*)::int FROM purchase.goods_return WHERE supplier_id = @_supplier", new { _supplier }));

        // The same save twice at once (a double click, a lost answer): one return, and both hear its number.
        var (key, rows) = (Guid.NewGuid(), await FilledAsync([Piece(tags[2], 7.777m)]));
        var twins = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ => Id((await DataAsync(await SendReturnAsync(rows, key)))["return"]!)));
        Assert.Single(twins.Distinct());
    }

    [Fact]
    public async Task A_return_beside_a_sale()
    {
        for (var i = 0; i < 4; i++)
        {
            var (_, tags) = await BillRAsync();
            var held = await HoldAsync(tags[0]);
            var rows = await FilledAsync([Piece(tags[1], 5.350m), Piece(tags[0], 4.120m)]);
            var (back, sale) = await TogetherAsync(SendReturnAsync(rows), PostAsync(held));
            Assert.True(back.IsSuccessStatusCode != sale.IsSuccessStatusCode, $"return {back.StatusCode}, sale {sale.StatusCode}");
            Assert.Equal(sale.IsSuccessStatusCode ? ("SOLD", "IN_STOCK") : ("SENT_BACK", "SENT_BACK"), (await StatusAsync(tags[0]), await StatusAsync(tags[1])));
        }
    }

    [Fact]
    public async Task A_return_beside_a_weight_correction_a_transfer_and_a_label()
    {
        var other = await NewBranchAsync($"RM{_suffix}", "24", NewPrefix());
        for (var i = 0; i < 3; i++)
        {
            // The correction holds the tag and waits for its bill line; the return has a loose piece of the same line too.
            var bill = await BillAsync([(3, 30m, 90000m)]);
            var tag = await TagAsync(bill.Lines[0], 10m);
            var rows = await FilledAsync([Loose(bill.Lines[0], 1, 10m), Piece(tag, 10m)]);
            var (back, corrected) = await TogetherAsync(SendReturnAsync(rows), _shop.SendJsonAsync("/api/stock/tags/save", new
            {
                header = new { id = tag, rowVersion = 1, categoryId = _category, purityId = _purity, grossWt = 9.5m, makingType = "FIXED", makingValue = 100m, supplierId = _supplier },
            }, _manager));
            Assert.True(back.IsSuccessStatusCode != corrected.IsSuccessStatusCode, $"return {back.StatusCode}, correction {corrected.StatusCode}");

            var (_, tags) = await BillRAsync();
            (back, var moved) = await TogetherAsync(SendReturnAsync(await FilledAsync([Piece(tags[0], 4.120m)])),
                _shop.SendJsonAsync($"/api/stock/tags/{tags[0]}/transfer", new { rowVersion = 1, toBranchId = other }, _manager));
            Assert.True(back.IsSuccessStatusCode != moved.IsSuccessStatusCode, $"return {back.StatusCode}, transfer {moved.StatusCode}");

            // A label changes nothing about the piece: the return always goes through.
            (back, _) = await TogetherAsync(SendReturnAsync(await FilledAsync([Piece(tags[1], 5.350m)])),
                _shop.SendJsonAsync("/api/stock/labels/print", new { items = new[] { new { tagId = tags[1], printedBefore = 0 } } }, _manager));
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        }
    }

    [Fact]
    public async Task A_return_beside_a_cancel_a_close_and_a_tag_of_the_same_line()
    {
        for (var i = 0; i < 4; i++)
        {
            var bill = await BillAsync([(1, 10m, 30000m)]);
            var rows = await FilledAsync([Loose(bill.Lines[0], 1, 10m)]);
            var (back, cancelled) = await TogetherAsync(SendReturnAsync(rows), CancelBillAsync(bill.Id));
            Assert.True(back.IsSuccessStatusCode != cancelled.IsSuccessStatusCode, $"return {back.StatusCode}, cancel {cancelled.StatusCode}");

            bill = await BillAsync([(1, 10m, 30000m)]);
            rows = await FilledAsync([Loose(bill.Lines[0], 1, 10m)]);
            (back, var tagged) = await TogetherAsync(SendReturnAsync(rows), SendTagAsync(bill.Lines[0], 10m));
            Assert.True(back.IsSuccessStatusCode != tagged.IsSuccessStatusCode, $"return {back.StatusCode}, tag {tagged.StatusCode}");

            // A closed line may still go back, so only the close can be refused.
            bill = await BillAsync([(1, 10m, 30000m)]);
            rows = await FilledAsync([Loose(bill.Lines[0], 1, 10m)]);
            (back, _) = await TogetherAsync(SendReturnAsync(rows), CloseLineAsync(bill.Lines[0]));
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
            var page = (await BillPageAsync(bill.Id))["bill"]!;
            Assert.Equal((0, 0, 1), ((int)page["taggedPieces"]!, (int)page["closedPieces"]!, (int)page["returnedPieces"]!));
        }
    }

    [Fact]
    public async Task Two_returns_of_one_bill_share_it_without_a_paisa_too_many()
    {
        var (bill, tags) = await BillRAsync(other: 500m);
        var (one, two) = (await FilledAsync([Piece(tags[0], 4.120m)]), await FilledAsync([Piece(tags[1], 5.350m)]));
        var (first, second) = await TogetherAsync(SendReturnAsync(one), SendReturnAsync(two));
        // Whoever came second had worked out the GST without the first: they are told, unless it is the same to the paisa.
        Assert.Contains(HttpStatusCode.OK, new[] { first.StatusCode, second.StatusCode });
        if (!second.IsSuccessStatusCode) await RefusedAsync(second, Clash, "SUPPLIER_SHARE_CHANGED");
        foreach (var (tag, wt) in new[] { (tags[0], 4.120m), (tags[1], 5.350m), (tags[2], 7.777m) })
            if (await StatusAsync(tag) == "IN_STOCK") await ReturnAsync(Piece(tag, wt));
        Assert.Equal(3299.97m, await ScalarAsync<decimal>("SELECT sum(share_gst) FROM purchase.valid_return_line WHERE bill_id = @Id", new { bill.Id }));
    }
}
