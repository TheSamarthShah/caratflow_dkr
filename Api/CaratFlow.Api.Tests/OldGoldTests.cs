using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Clients.Cli;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// The old gold book (D22, migration 130) through the endpoints, with the API running as <c>caratflow_app</c> (D17). Packets come
/// from real bills. The figures are those of the plan's example: 10.250 g at 91.6 % is 9.389 g fine, ₹1,22,995.90 at ₹13,100; at 75 %
/// it is 7.688 g, ₹1,00,712.80, so ₹22,283.10 less.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class OldGoldTests(PostgresFixture db) : InvoiceTestBase(db), IAsyncLifetime
{
    private const string Url = "/api/old-gold";
    private string _manager = "", _owner = "";

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        await NewRateAsync(await FineGoldAsync(), 13200m, 13100m);
        _manager = await SignInAsync(RoleLogins.Manager, _branch);
        _owner = await SignInAsync(RoleLogins.Owner, _branch);
    }

    // ---- taken in, weighed ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_posted_bill_makes_one_packet_per_line_and_the_list_to_weigh_tells_nothing_about_them()
    {
        var bill = await BillAsync(_token, two: true);
        var waiting = await WaitingAsync(_manager);
        Assert.Equal([$"{No(bill)}-1", $"{No(bill)}-2"], waiting.Select(w => (string)w!["lotNo"]!));
        Assert.All(waiting, w => Assert.False((bool)w!["mine"]!));
        Assert.All(await WaitingAsync(_token), w => Assert.True((bool)w!["mine"]!));
        // BLIND: exactly these fields. A new one must be thought about here first.
        Assert.Equal(["id", "lotNo", "metalType", "mine", "missing", "takenBy", "takenOn"],
            waiting[0]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_second_person_weighs_and_the_difference_is_exact_stored_once_and_needs_a_reason()
    {
        var bill = await BillAsync(_token);
        var lot = await LotAsync(bill);
        await RefusedAsync(await WeighAsync(_token, lot), HttpStatusCode.Forbidden, MessageCodes.OldGoldOwnPacket);

        var key = Guid.NewGuid();
        var result = await DataAsync(await WeighAsync(_manager, lot, touch: 75m, key: key));
        var check = result["check"]!;
        Assert.Equal((7.688m, 0m, -1.701m, -22283.10m), (Dec(check, "fineWt"), Dec(check, "grossDiffWt"), Dec(check, "fineDiffWt"), Dec(check, "diffAmount")));
        Assert.Equal((true, false, 500m, "SAFE", 122995.90m), ((bool)check["needsReason"]!, (bool)check["samePerson"]!, Dec(check, "limitAmount"),
            (string)result["lot"]!["place"]!, Dec(result["lot"]!, "amount")));

        // A lost answer: the same key answers the same weighing, whatever else is in it.
        var again = await DataAsync(await WeighAsync(_manager, lot, touch: 91.6m, key: key));
        Assert.Equal((true, (long)check["id"]!, 75m), ((bool)again["alreadySaved"]!, (long)again["check"]!["id"]!, Dec(again["check"]!, "touchPercent")));

        // The reason: once. The same words again are no error, others are.
        var reason = $"{Url}/checks/{check["id"]}/reason";
        await RefusedAsync(await _http.SendJsonAsync(reason, new { reason = " " }, _manager), HttpStatusCode.UnprocessableEntity, MessageCodes.FieldRequired);
        await RefusedAsync(await _http.SendJsonAsync(reason, new { reason = "Not my packet" }, _token), HttpStatusCode.Forbidden, MessageCodes.OldGoldRoleNotAllowed);
        for (var i = 0; i < 2; i++)
            Assert.Equal("Touchstone was wrong", (string)(await DataAsync(await _http.SendJsonAsync(reason, new { reason = "Touchstone was wrong" }, _manager)))["reason"]!);
        await RefusedAsync(await _http.SendJsonAsync(reason, new { reason = "Something else" }, _manager), HttpStatusCode.Conflict, MessageCodes.OldGoldNoted);

        // The book: the difference, both people, and the sums per person.
        var book = await ListAsync("DIFFERENCE");
        var row = Assert.Single(book["lots"]!.AsArray())!;
        Assert.Equal((-22283.10m, false, 1), (Dec(row, "diffAmount"), (bool)row["reasonMissing"]!, (int)row["checks"]!));
        var person = Assert.Single(book["people"]!.AsArray())!;
        Assert.Equal((1, 122995.90m, 0, -22283.10m), ((int)person["packets"]!, Dec(person, "amount"), (int)person["open"]!, Dec(person, "diffAmount")));
        Assert.Empty((await ListAsync("OPEN"))["lots"]!.AsArray());
        var detail = await DataAsync(await _http.SendJsonAsync($"{Url}/{lot}", null, _manager, HttpMethod.Get));
        Assert.Equal(["COUNTER", "SAFE"], detail["moves"]!.AsArray().Select(m => (string)m!["toPlace"]!));
    }

    [Fact]
    public async Task A_cashier_weighs_another_ones_packet_but_never_one_in_the_safe_and_both_weighings_stay()
    {
        var lot = await LotAsync(await BillAsync(_manager));
        var first = (await DataAsync(await WeighAsync(_token, lot, touch: 90m)))["check"]!;
        await RefusedAsync(await WeighAsync(_token, lot), HttpStatusCode.Conflict, MessageCodes.OldGoldInSafe);
        var second = (await DataAsync(await WeighAsync(_owner, lot)))["check"]!;
        Assert.Equal((2, 0m, false), ((int)second["checkNo"]!, Dec(second, "diffAmount"), (bool)second["needsReason"]!));
        var row = Assert.Single((await ListAsync("SAFE"))["lots"]!.AsArray())!;
        Assert.Equal((Dec(first, "diffAmount"), 0m), (Dec(row, "firstDiffAmount"), Dec(row, "diffAmount")));
    }

    [Fact]
    public async Task An_owner_alone_in_the_shop_may_weigh_what_they_took_and_it_is_marked()
    {
        var lot = await LotAsync(await BillAsync(_owner));
        Assert.True((bool)(await DataAsync(await WeighAsync(_owner, lot)))["check"]!["samePerson"]!);
        Assert.True((bool)Assert.Single((await ListAsync("ALL"))["lots"]!.AsArray())!["samePerson"]!);
    }

    [Fact]
    public async Task What_is_typed_is_never_rounded_and_makes_sense()
    {
        var lot = await LotAsync(await BillAsync(_token));
        async Task FailsAsync(string code, string field, object body) =>
            Assert.Equal(field, (await RefusedAsync(await _http.SendJsonAsync($"{Url}/checks", body, _manager), HttpStatusCode.UnprocessableEntity, code)).Field);
        var checkKey = Guid.NewGuid();
        await FailsAsync(MessageCodes.TooManyDecimals, "grossWt", new { checkKey, lotId = lot, found = true, grossWt = 1.0005m, touchPercent = 90m });
        await FailsAsync(MessageCodes.ValidationError, "lessWt", new { checkKey, lotId = lot, found = true, grossWt = 1m, lessWt = 1m, touchPercent = 90m });
        await FailsAsync(MessageCodes.ValidationError, "touchPercent", new { checkKey, lotId = lot, found = true, grossWt = 1m, touchPercent = 100.1m });
        await FailsAsync(MessageCodes.FieldRequired, "touchPercent", new { checkKey, lotId = lot, found = true, grossWt = 1m });
        await FailsAsync(MessageCodes.FieldRequired, "found", new { checkKey, lotId = lot });
        Assert.Single(await WaitingAsync(_manager)); // nothing was stored
    }

    // ---- voids ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_void_gives_the_packet_back_from_the_counter_and_needs_a_manager_once_it_is_in_the_safe()
    {
        var atCounter = await BillAsync(_token);
        await DataAsync(await VoidAsync(_token, atCounter));
        Assert.Empty(await WaitingAsync(_manager));

        var bill = await BillAsync(_token);
        var lot = await LotAsync(bill);
        await DataAsync(await WeighAsync(_manager, lot));
        await RefusedAsync(await VoidAsync(_token, bill), HttpStatusCode.Forbidden, MessageCodes.OldGoldVoidSafe);
        Assert.Equal("POSTED", (string)(await GetAsync(Id(bill)))["status"]!); // the whole void was undone
        await DataAsync(await VoidAsync(_manager, bill));
        Assert.Equal("RETURNED", await PlaceAsync(lot));
        await RefusedAsync(await WeighAsync(_owner, lot), HttpStatusCode.Conflict, MessageCodes.OldGoldReturned);
        Assert.Equal(2, (await ListAsync("RETURNED"))["lots"]!.AsArray().Count);
    }

    [Fact]
    public async Task A_missing_packet_stops_the_void_until_somebody_finds_it()
    {
        var bill = await BillAsync(_token);
        var lot = await LotAsync(bill);
        var check = (await DataAsync(await WeighAsync(_manager, lot, found: false)))["check"]!;
        Assert.Equal((-122995.90m, true), (Dec(check, "diffAmount"), (bool)check["needsReason"]!));
        Assert.True((bool)Assert.Single(await WaitingAsync(_manager))!["missing"]!); // still on the list to weigh
        await RefusedAsync(await VoidAsync(_owner, bill), HttpStatusCode.Conflict, MessageCodes.OldGoldVoidMissing);

        await DataAsync(await WeighAsync(_manager, lot));
        Assert.Equal("SAFE", await PlaceAsync(lot));
        await DataAsync(await VoidAsync(_owner, bill));
        Assert.Equal("RETURNED", await PlaceAsync(lot));
    }

    // ---- at the same moment --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_same_weighing_sent_twice_at_once_is_stored_once()
    {
        var lot = await LotAsync(await BillAsync(_manager));
        var key = Guid.NewGuid();
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => WeighAsync(_token, lot, key: key)));
        var ids = new HashSet<long>();
        foreach (var answer in answers) ids.Add((long)(await DataAsync(answer))["check"]!["id"]!);
        Assert.Single(ids);
        await using var conn = Db.OpenAppClient(Client);
        Assert.Equal(1, await conn.ExecuteScalarAsync<int>("SELECT count(*)::int FROM oldgold.lot_check WHERE lot_id = @lot", new { lot }));
    }

    /// <summary>Whoever is first: the packet ends with the customer, and the weighing is either stored before that or refused.</summary>
    [Fact]
    public async Task A_void_and_a_weighing_at_the_same_moment_never_leave_a_returned_packet_in_the_safe()
    {
        for (var i = 0; i < 5; i++)
        {
            var bill = await BillAsync(_token);
            var lot = await LotAsync(bill);
            var weigh = WeighAsync(_manager, lot);
            var gone = VoidAsync(_owner, bill);
            await Task.WhenAll(weigh, gone);
            await DataAsync(await gone);
            var weighed = await weigh;
            if (weighed.StatusCode != HttpStatusCode.OK) await RefusedAsync(weighed, HttpStatusCode.Conflict, MessageCodes.OldGoldReturned);
            Assert.Equal("RETURNED", await PlaceAsync(lot));
        }
    }

    // ---- who, where, and the database itself ----------------------------------------------------------------------------------

    [Fact]
    public async Task Another_branch_neither_sees_nor_weighs_the_packet()
    {
        var lot = await LotAsync(await BillAsync(_token));
        var other = await SignInAsync(RoleLogins.Manager, await NewBranchAsync($"OG{_suffix}", "24", NewPrefix()));
        Assert.Empty(await WaitingAsync(other));
        await RefusedAsync(await WeighAsync(other, lot), HttpStatusCode.NotFound, MessageCodes.NotFound);
        await RefusedAsync(await _http.SendJsonAsync($"{Url}/{lot}", null, other, HttpMethod.Get), HttpStatusCode.NotFound, MessageCodes.NotFound);
    }

    [Fact]
    public async Task The_app_login_can_neither_invent_nor_change_nor_move_a_packet()
    {
        var lot = await LotAsync(await BillAsync(_token));
        await DataAsync(await WeighAsync(_manager, lot));
        foreach (var sql in new[]
        {
            "UPDATE oldgold.lot SET place = 'COUNTER' WHERE id = @lot", "DELETE FROM oldgold.lot WHERE id = @lot",
            "INSERT INTO oldgold.lot_move (lot_id, to_place, moved_at) VALUES (@lot, 'SAFE', NOW())", "UPDATE oldgold.lot_check SET diff_amount = 0 WHERE lot_id = @lot",
            "DELETE FROM oldgold.lot_check WHERE lot_id = @lot",
        }) await DbRefusesAsync("42501", sql, lot, owner: false);
        foreach (var sql in new[]
        {
            "UPDATE oldgold.lot SET amount = 1 WHERE id = @lot", "UPDATE oldgold.lot_check SET diff_amount = 0 WHERE lot_id = @lot",
            "DELETE FROM oldgold.lot_move WHERE lot_id = @lot", "TRUNCATE oldgold.lot_note",
        }) await DbRefusesAsync("CFG01", sql, lot, owner: true);

        // Forged results are thrown away: the database works them out itself.
        await using var conn = Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = await UserIdAsync(RoleLogins.Owner) }, tx);
        var (diff, needs, by) = await conn.QuerySingleAsync<(decimal, bool, string)>("""
            INSERT INTO oldgold.lot_check (lot_id, check_key, business_day, found, gross_wt, less_wt, touch_percent, diff_amount, needs_reason, checked_by)
            VALUES (@lot, gen_random_uuid(), CURRENT_DATE, TRUE, 10.5, 0.25, 75, 0, FALSE, 'somebody') RETURNING diff_amount, needs_reason, checked_by
            """, new { lot }, tx);
        Assert.Equal((-22283.10m, true, await UserIdAsync(RoleLogins.Owner)), (diff, needs, by));
        await tx.RollbackAsync();
    }

    /// <summary>Every test of the whole run posted its bills in this database, so this covers every way a bill is posted.</summary>
    [Fact]
    public async Task Every_posted_line_of_old_gold_has_exactly_its_packet()
    {
        await BillAsync(_token, two: true);
        await using var conn = Db.OpenClient(Client);
        Assert.Empty(await conn.QueryAsync<string>("""
            SELECT i.invoice_no || '/' || o.line_no FROM sales.invoice i JOIN sales.invoice_old_gold o ON o.invoice_id = i.id
            LEFT JOIN oldgold.lot l ON l.invoice_old_gold_id = o.id AND l.lot_no = i.invoice_no || '-' || o.line_no
                 AND (l.branch_id, l.gross_wt, l.fine_wt, l.amount) = (i.branch_id, o.gross_wt, o.fine_wt, o.amount)
            WHERE i.status = 'POSTED' AND l.id IS NULL
            """));
    }

    [Fact]
    public async Task The_limit_is_the_shops_own()
    {
        Task<int> SetAsync(string amount) => CaratFlowCli.RunAsync(["client", "set-old-gold-limit", "--client", Client.Code, $"--amount={amount}"],
            new CliContext(Db.ControlConnectionString, Db.ClientTemplate, new StringWriter(), new StringWriter(), TextReader.Null, TimeProvider.System));
        try
        {
            foreach (var bad in new[] { "-1", "x", "1.555", "100001" }) Assert.Equal(CaratFlowCli.ExitUsage, await SetAsync(bad));
            Assert.Equal(CaratFlowCli.ExitOk, await SetAsync("22283.10"));
            var lot = await LotAsync(await BillAsync(_token));
            Assert.False((bool)(await DataAsync(await WeighAsync(_manager, lot, touch: 75m)))["check"]!["needsReason"]!); // exactly the limit
        }
        finally { Assert.Equal(CaratFlowCli.ExitOk, await SetAsync("500")); }
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    private static decimal Dec(JsonNode node, string field) => (decimal)node[field]!;
    private static long Id(JsonNode bill) => (long)bill["id"]!;
    private static string No(JsonNode bill) => (string)bill["invoiceNo"]!;

    /// <summary>A posted bill that took 10.250 g net at 91.6 %, the rest paid by UPI.</summary>
    private async Task<JsonNode> BillAsync(string token, bool two = false)
    {
        var chain = new { description = "Old chain", metalType = "GOLD", grossWt = 10.5m, lessWt = 0.25m, touchPercent = 91.6m };
        var body = JsonSerializer.SerializeToNode(new
        {
            custName = "Old gold customer", custPhone = $"97{Random.Shared.Next(10_000_000, 99_999_999)}", custAddress = "5 MG Road",
            lines = new[] { new { tagId = await NewTagAsync(30m), tagRowVersion = 1 } },
            oldGold = two ? new[] { chain, new { description = "Old ring", metalType = "GOLD", grossWt = 1m, lessWt = 0m, touchPercent = 75m } } : [chain],
        }, JsonSerializerOptions.Web)!;
        var net = (decimal)(await OkAsync("calculate", body, token: token))["bill"]!["totals"]!["netPayable"]!;
        body["payments"] = JsonSerializer.SerializeToNode(new[] { new { mode = "UPI", amount = net, reference = "UTR1" } }, JsonSerializerOptions.Web);
        var draft = (await OkAsync("save", body, token: token))["bill"]!;
        return (await OkAsync($"{Id(draft)}/post", new { rowVersion = (int)draft["rowVersion"]! }, token: token))["bill"]!;
    }

    private Task<HttpResponseMessage> VoidAsync(string token, JsonNode bill) => _http.SendJsonAsync($"{Base}/{Id(bill)}/void", new
    {
        rowVersion = (int)bill["rowVersion"]!, reason = "Customer changed their mind", oldGoldReturned = true,
        refunds = new[] { new { mode = "UPI", amount = (decimal)bill["totals"]!["paidTotal"]!, reference = "UTR2" } },
    }, token);

    private Task<HttpResponseMessage> WeighAsync(string token, long lot, bool found = true, decimal touch = 91.6m, Guid? key = null) =>
        _http.SendJsonAsync($"{Url}/checks", found
            ? new { checkKey = key ?? Guid.NewGuid(), lotId = lot, found, grossWt = 10.5m, lessWt = 0.25m, touchPercent = touch }
            : new { checkKey = key ?? Guid.NewGuid(), lotId = lot, found }, token);

    private async Task<JsonArray> WaitingAsync(string token) =>
        (await DataAsync(await _http.SendJsonAsync($"{Url}/waiting", null, token, HttpMethod.Get))).AsArray();

    private async Task<JsonNode> ListAsync(string show) => await DataAsync(await _http.SendJsonAsync($"{Url}/list", new { show }, _manager));

    private async Task<long> LotAsync(JsonNode bill)
    {
        await using var conn = Db.OpenAppClient(Client);
        return await conn.ExecuteScalarAsync<long>("SELECT id FROM oldgold.lot WHERE invoice_id = @Id ORDER BY id LIMIT 1", new { Id = Id(bill) });
    }

    private async Task<string> PlaceAsync(long lot)
    {
        await using var conn = Db.OpenAppClient(Client);
        return (await conn.ExecuteScalarAsync<string>("SELECT place FROM oldgold.lot WHERE id = @lot", new { lot }))!;
    }

    private async Task<string> UserIdAsync(string login)
    {
        await using var conn = Db.OpenClient(Client);
        return (await conn.ExecuteScalarAsync<string>("SELECT id FROM core.users WHERE username = @login", new { login }))!;
    }

    private static async Task<Common.Models.ApiMessage> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal(code, message.Code);
        Assert.NotEqual(code, message.Text); // it has a seeded text
        return message;
    }

    private async Task DbRefusesAsync(string state, string sql, long lot, bool owner)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = Client.UserId }, tx);
        var error = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { lot }, tx));
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }
}
