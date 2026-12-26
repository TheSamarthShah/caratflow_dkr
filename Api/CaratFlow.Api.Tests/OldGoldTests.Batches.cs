using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Old gold that leaves the safe (D22, step 2, migration 131). The packet of <c>BillAsync</c> has 9.389 g fine. A bar of 9.300 g at
/// 99.5 % has 9.254 g (9.2535, rounded once), so 0.135 g is lost: 1.44 %.
/// </summary>
public sealed partial class OldGoldTests
{
    [Fact]
    public async Task A_melted_batch_tells_the_loss_and_its_bar_is_weighed_blind_by_somebody_else()
    {
        var lot = await InSafeAsync();
        var (key, party) = (Guid.NewGuid(), await NewPartyAsync("24", null));
        await RefusedAsync(await SendAsync(_token, party, [lot]), HttpStatusCode.Forbidden, MessageCodes.PermissionDenied);
        var sent = await DataAsync(await SendAsync(_manager, party, [lot], key));
        var batch = sent["detail"]!["batch"]!;
        Assert.Matches("/OG/0001$", (string)batch["batchNo"]!);
        Assert.Equal((1, 10.5m, 9.389m, 122995.90m, "CH-7"), ((int)batch["packets"]!, Dec(batch, "grossWt"), Dec(batch, "fineWt"), Dec(batch, "amount"), (string)batch["paperNo"]!));
        Assert.Null(batch["outcome"]);
        Assert.Equal("SENT", await PlaceAsync(lot));

        // A lost answer: the same key answers the same batch.
        var again = await DataAsync(await SendAsync(_manager, party, [lot], key));
        Assert.Equal((true, Id(batch)), ((bool)again["alreadySaved"]!, Id(again["detail"]!["batch"]!)));
        await RefusedAsync(await SendAsync(_owner, party, [lot]), HttpStatusCode.Conflict, MessageCodes.OldGoldNotInSafe);
        Assert.Equal(Id(batch), Id(Assert.Single((await BatchesAsync("OUT"))["batches"]!.AsArray())!));

        // The result, and the same one again.
        var result = Guid.NewGuid();
        for (var i = 0; i < 2; i++)
        {
            var done = await DataAsync(await FinishAsync(_manager, Id(batch), "MELTED", barWt: 9.3m, touch: 99.5m, key: result));
            var b = done["detail"]!["batch"]!;
            Assert.Equal((i == 1, 9.254m, 0.135m, 1.44m, $"{(string)batch["batchNo"]!}-BAR"),
                ((bool)done["alreadySaved"]!, Dec(b, "fineBackWt"), Dec(b, "lossWt"), Dec(b, "lossPercent"), (string)b["barNo"]!));
        }
        await RefusedAsync(await FinishAsync(_owner, Id(batch), "BACK"), HttpStatusCode.Conflict, MessageCodes.OldGoldBatchDone);
        Assert.Equal("MELTED", await PlaceAsync(lot));
        await RefusedAsync(await WeighAsync(_owner, lot), HttpStatusCode.Conflict, MessageCodes.OldGoldGone);

        // The bar waits at the counter. The list to weigh still tells nothing about it, and who recorded it can't weigh it.
        var bar = Assert.Single(await WaitingAsync(_token))!;
        Assert.Equal(["id", "lotNo", "metalType", "mine", "missing", "takenBy", "takenOn"], bar.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        await RefusedAsync(await WeighBarAsync(_manager, Id(bar)), HttpStatusCode.Forbidden, MessageCodes.OldGoldOwnPacket);
        var check = (await DataAsync(await WeighBarAsync(_token, Id(bar))))["check"]!;
        Assert.Equal((0m, 0m, false), (Dec(check, "fineDiffWt"), Dec(check, "diffAmount"), (bool)check["needsReason"]!)); // no paise from the rounded rate
        var inSafe = Assert.Single(await SafeAsync(_manager))!;
        Assert.Equal((true, 9.254m, 122995.90m), ((bool)inSafe["bar"]!, Dec(inSafe, "fineWt"), Dec(inSafe, "amount")));

        // Per receiver, and the bar is nobody's "taken in".
        var receiver = Assert.Single((await BatchesAsync("ALL"))["receivers"]!.AsArray())!;
        Assert.Equal((1, 9.389m, 9.254m, 0.135m, 1.44m), ((int)receiver["batches"]!, Dec(receiver, "expectedWt"), Dec(receiver, "backWt"), Dec(receiver, "lossWt"), Dec(receiver, "lossPercent")));
        Assert.Equal(1, (int)Assert.Single((await ListAsync("ALL"))["people"]!.AsArray())!["packets"]!);
    }

    [Fact]
    public async Task What_must_come_back_is_the_second_weighing_not_the_bill()
    {
        var lot = await LotAsync(await BillAsync(_token));
        await DataAsync(await WeighAsync(_manager, lot, touch: 75m));
        Assert.Equal(7.688m, Dec(Assert.Single(await SafeAsync(_manager))!, "fineWt"));
        var batch = (await DataAsync(await SendAsync(_manager, await NewPartyAsync("24", null), [lot])))["detail"]!["batch"]!;
        Assert.Equal((7.688m, 122995.90m), (Dec(batch, "fineWt"), Dec(batch, "amount")));
    }

    [Fact]
    public async Task Sold_or_came_back_or_taken_out_and_never_a_void_once_it_is_gone()
    {
        var party = await NewPartyAsync("24", null);
        var bill = await BillAsync(_token);
        var lot = await LotAsync(bill);
        await DataAsync(await WeighAsync(_manager, lot));

        // Came back as it was: at the counter again, to be weighed again.
        var first = (await DataAsync(await SendAsync(_manager, party, [lot])))["detail"]!["batch"]!;
        await RefusedAsync(await VoidAsync(_owner, bill), HttpStatusCode.Conflict, MessageCodes.OldGoldVoidGone);
        await DataAsync(await FinishAsync(_manager, Id(first), "BACK"));
        Assert.Equal("COUNTER", await PlaceAsync(lot));
        await RefusedAsync(await SendAsync(_manager, party, [lot]), HttpStatusCode.Conflict, MessageCodes.OldGoldNotInSafe);
        await DataAsync(await WeighAsync(_manager, lot));

        // Sold: a weight left in the form is not stored.
        var second = (await DataAsync(await SendAsync(_manager, party, [lot])))["detail"]!["batch"]!;
        var sold = (await DataAsync(await FinishAsync(_manager, Id(second), "SOLD", barWt: 1m, touch: 1m, sale: 121000.50m)))["detail"]!["batch"]!;
        Assert.Equal(121000.50m, Dec(sold, "saleAmount"));
        Assert.Null(sold["barWt"]);
        Assert.Null(sold["lossWt"]);
        await RefusedAsync(await VoidAsync(_owner, bill), HttpStatusCode.Conflict, MessageCodes.OldGoldVoidGone);
        Assert.Equal("POSTED", (string)(await GetAsync(Id(bill)))["status"]!);

        // Taken out with a reason: once; the same words again are no error, others are.
        var other = await InSafeAsync();
        await RefusedAsync(await UseAsync(_token, other, "New ring"), HttpStatusCode.Forbidden, MessageCodes.PermissionDenied);
        for (var i = 0; i < 2; i++)
        {
            var detail = await DataAsync(await UseAsync(_manager, other, "New ring"));
            Assert.Equal(("USED", "New ring"), ((string)detail["lot"]!["place"]!, (string)detail["lot"]!["useReason"]!));
        }
        await RefusedAsync(await UseAsync(_manager, other, "Something else"), HttpStatusCode.Conflict, MessageCodes.OldGoldAlreadyUsed);
        Assert.Equal(2, (await ListAsync("GONE"))["lots"]!.AsArray().Count);
    }

    [Fact]
    public async Task A_batch_is_all_or_none_of_one_metal_and_of_this_branch()
    {
        var party = await NewPartyAsync("24", null);
        var ready = await InSafeAsync();
        var atCounter = await LotAsync(await BillAsync(_token));
        await RefusedAsync(await SendAsync(_manager, party, [ready, atCounter]), HttpStatusCode.Conflict, MessageCodes.OldGoldNotInSafe);
        Assert.Equal("SAFE", await PlaceAsync(ready)); // nothing of it was stored
        Assert.Empty((await BatchesAsync("ALL"))["batches"]!.AsArray());

        await RefusedAsync(await SendAsync(_manager, 0, [ready]), HttpStatusCode.UnprocessableEntity, MessageCodes.OldGoldPartyInvalid);
        await RefusedAsync(await SendAsync(_manager, party, []), HttpStatusCode.UnprocessableEntity, MessageCodes.FieldRequired);

        var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"OH{_suffix}", "24", NewPrefix()));
        Assert.Empty(await SafeAsync(other));
        await RefusedAsync(await SendAsync(other, party, [ready]), HttpStatusCode.NotFound, MessageCodes.NotFound);
        await RefusedAsync(await UseAsync(other, ready, "x"), HttpStatusCode.NotFound, MessageCodes.NotFound);
        var batch = Id((await DataAsync(await SendAsync(_manager, party, [ready])))["detail"]!["batch"]!);
        await RefusedAsync(await FinishAsync(other, batch, "BACK"), HttpStatusCode.NotFound, MessageCodes.NotFound);
        await RefusedAsync(await _http.SendJsonAsync($"{Url}/batches/{batch}", null, other, HttpMethod.Get), HttpStatusCode.NotFound, MessageCodes.NotFound);

        async Task FailsAsync(string code, string field, object body) =>
            Assert.Equal(field, (await RefusedAsync(await _http.SendJsonAsync($"{Url}/batches/{batch}/result", body, _manager), HttpStatusCode.UnprocessableEntity, code)).Field);
        var resultKey = Guid.NewGuid();
        await FailsAsync(MessageCodes.TooManyDecimals, "barWt", new { resultKey, outcome = "MELTED", barWt = 1.0005m, touchPercent = 99m });
        await FailsAsync(MessageCodes.ValidationError, "touchPercent", new { resultKey, outcome = "MELTED", barWt = 1m, touchPercent = 100.1m });
        await FailsAsync(MessageCodes.FieldRequired, "saleAmount", new { resultKey, outcome = "SOLD" });
        await FailsAsync(MessageCodes.ValidationError, "outcome", new { resultKey, outcome = "LOST" });
    }

    // ---- at the same moment --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_same_batch_and_the_same_result_sent_at_once_are_stored_once()
    {
        var (lot, party, key, result) = (await InSafeAsync(), await NewPartyAsync("24", null), Guid.NewGuid(), Guid.NewGuid());
        var batches = new HashSet<long>();
        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(_manager, party, [lot], key))))
            batches.Add(Id((await DataAsync(answer))["detail"]!["batch"]!));
        var id = Assert.Single(batches);
        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => FinishAsync(_manager, id, "MELTED", barWt: 9.3m, touch: 99.5m, key: result))))
            await DataAsync(answer);
        await using var conn = Db.OpenAppClient(Client);
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM oldgold.lot WHERE batch_id = @id", new { id }));
    }

    /// <summary>Whoever is first wins, the other is refused; the packet is never both with the customer and with the refiner.</summary>
    [Fact]
    public async Task A_void_and_a_batch_at_the_same_moment_never_both_happen()
    {
        var party = await NewPartyAsync("24", null);
        for (var i = 0; i < 5; i++)
        {
            var bill = await BillAsync(_token);
            var lot = await LotAsync(bill);
            await DataAsync(await WeighAsync(_manager, lot));
            var send = SendAsync(_manager, party, [lot]);
            var gone = VoidAsync(_owner, bill);
            await Task.WhenAll(send, gone);
            var (sent, voided) = ((await send).StatusCode == HttpStatusCode.OK, (await gone).StatusCode == HttpStatusCode.OK);
            Assert.True(sent != voided, $"sent {sent}, voided {voided}");
            if (sent) await RefusedAsync(await gone, HttpStatusCode.Conflict, MessageCodes.OldGoldVoidGone);
            else await RefusedAsync(await send, HttpStatusCode.Conflict, MessageCodes.OldGoldNotInSafe);
            Assert.Equal(sent ? "SENT" : "RETURNED", await PlaceAsync(lot));
        }
    }

    [Fact]
    public async Task The_app_login_can_neither_change_a_batch_nor_add_to_it_later()
    {
        var lot = await InSafeAsync();
        await DataAsync(await SendAsync(_manager, await NewPartyAsync("24", null), [lot]));
        var late = await InSafeAsync();
        foreach (var sql in new[]
        {
            "UPDATE oldgold.batch_lot SET fine_wt = 1 WHERE lot_id = @lot", "DELETE FROM oldgold.batch_lot WHERE lot_id = @lot",
            "UPDATE oldgold.batch SET party_id = 1", "DELETE FROM oldgold.batch_result", "UPDATE oldgold.lot_use SET reason = 'x'",
        }) await DbRefusesAsync("42501", sql, lot, owner: false);
        await DbRefusesAsync("CFG01", "UPDATE oldgold.batch_lot SET fine_wt = 1 WHERE lot_id = @lot", lot, owner: true);
        await using var conn = Db.OpenAppClient(Client);
        var batch = await conn.ExecuteScalarAsync<long>("SELECT batch_id FROM oldgold.batch_lot WHERE lot_id = @lot", new { lot });
        await DbRefusesAsync("CFG11", $"INSERT INTO oldgold.batch_lot (batch_id, lot_id) VALUES ({batch}, @lot)", late, owner: false);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    /// <summary>A packet of 9.389 g fine that the manager weighed: in the safe.</summary>
    private async Task<long> InSafeAsync()
    {
        var lot = await LotAsync(await BillAsync(_token));
        await DataAsync(await WeighAsync(_manager, lot));
        return lot;
    }

    private Task<HttpResponseMessage> SendAsync(string token, long party, long[] lots, Guid? key = null) =>
        _http.SendJsonAsync($"{Url}/batches", new { batchKey = key ?? Guid.NewGuid(), partyId = party, lotIds = lots, paperNo = "CH-7" }, token);

    private Task<HttpResponseMessage> FinishAsync(string token, long batch, string outcome, decimal? barWt = null, decimal? touch = null, decimal? sale = null, Guid? key = null) =>
        _http.SendJsonAsync($"{Url}/batches/{batch}/result",
            new { resultKey = key ?? Guid.NewGuid(), outcome, barWt, touchPercent = touch, saleAmount = sale }, token);

    private Task<HttpResponseMessage> UseAsync(string token, long lot, string reason) => _http.SendJsonAsync($"{Url}/{lot}/use", new { reason }, token);

    private Task<HttpResponseMessage> WeighBarAsync(string token, long lot) =>
        _http.SendJsonAsync($"{Url}/checks", new { checkKey = Guid.NewGuid(), lotId = lot, found = true, grossWt = 9.3m, touchPercent = 99.5m }, token);

    private async Task<JsonArray> SafeAsync(string token) =>
        (await DataAsync(await _http.SendJsonAsync($"{Url}/safe", null, token, HttpMethod.Get)))["lots"]!.AsArray();

    private async Task<JsonNode> BatchesAsync(string show) => await DataAsync(await _http.SendJsonAsync($"{Url}/batches/list", new { show }, _manager));
}
