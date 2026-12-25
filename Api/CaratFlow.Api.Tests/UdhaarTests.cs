using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Udhaar (D24, migration 124) through the endpoints, with the API running as <c>caratflow_app</c> (D17), on its own clock in
/// June 2027. This part: bills whose rest goes on the customer's account.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class UdhaarTests(PostgresFixture db) : InvoiceTestBase(db), IAsyncLifetime
{
    private FakeTimeProvider _clock = null!;
    private CaratFlowApp _app = null!;
    private HttpClient _shop = null!;

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _clock = new FakeTimeProvider(Ist(14, 10));
        _app = Db.CreateClockedApp(_clock);
        _shop = _app.CreateClient();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        _shop.Dispose();
        await _app.DisposeAsync();
    }

    // ---- the limit -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(100000, 20000, 60000, true)]   // 80,000 of 1,00,000
    [InlineData(100000, 40000, 60000, true)]   // exactly the limit
    [InlineData(100000, 40000.01, 60000, false)]
    [InlineData(0, 0, 1, false)]               // 0 = no udhaar
    [InlineData(0, -25000, 25000, true)]       // limit 0, but the shop owes the customer: credit may be used
    [InlineData(0, -25000, 25000.01, false)]
    public async Task The_rest_goes_on_the_account_up_to_the_limit(decimal limit, decimal owes, decimal rest, bool allowed)
    {
        (owes, rest) = (Paise(owes), Paise(rest));
        var party = await CustomerAsync(limit);
        if (owes != 0) await OpeningRowAsync(party, owes);

        var response = await PostAsync(await DraftAsync(party, 80000m, rest));
        if (allowed)
        {
            var bill = (await DataAsync(response))["bill"]!;
            Assert.Equal(("POSTED", true), ((string)bill["status"]!, (bool)bill["restOnUdhaar"]!));
            Assert.Equal(80000m - rest, (decimal)bill["totals"]!["paidTotal"]!);
        }
        else
        {
            var message = await RefusedAsync(response, HttpStatusCode.UnprocessableEntity, MessageCodes.UdhaarOverLimit);
            Assert.Equal((owes, rest, owes + rest, limit, owes + rest - limit),
                (Param(message, "owes"), Param(message, "rest"), Param(message, "after"), Param(message, "limit"), Param(message, "over")));
        }
        Assert.Equal(allowed ? owes + rest : owes, await BalanceAsync(party));
    }

    [Fact]
    public async Task Without_the_flag_an_underpaid_bill_is_refused_as_before_and_a_walk_in_never_gets_udhaar()
    {
        var party = await CustomerAsync(100000m);
        await RefusedAsync(await PostAsync(await DraftAsync(party, 20000m, 5000m, udhaar: false)), HttpStatusCode.UnprocessableEntity, MessageCodes.BillNotFullyPaid);

        var walkIn = await SaveAsync(party: null, 20000m, 5000m);
        Assert.Equal(MessageCodes.UdhaarNeedsParty, (string)Assert.Single(walkIn["warnings"]!.AsArray())!["code"]!); // told on the draft already
        await RefusedAsync(await PostAsync(walkIn["bill"]!), HttpStatusCode.UnprocessableEntity, MessageCodes.UdhaarNeedsParty);
        Assert.Equal(0m, await BalanceAsync(party));
    }

    /// <summary>Owes 80,000 of 1,00,000; two counters post 15,000 each. The second waits for the customer's row and then sees 95,000.</summary>
    [Fact]
    public async Task Two_counters_cannot_pass_the_limit_together()
    {
        var party = await CustomerAsync(100000m);
        await OpeningRowAsync(party, 80000m);
        var (first, second) = (await DraftAsync(party, 20000m, 15000m), await DraftAsync(party, 20000m, 15000m));

        var answers = await WhilePartyLockedAsync(party, () => PostAsync(first), () => PostAsync(second));

        Assert.Equal(HttpStatusCode.OK, answers[0].StatusCode);
        Assert.Equal(10000m, Param(await RefusedAsync(answers[1], HttpStatusCode.UnprocessableEntity, MessageCodes.UdhaarOverLimit), "over"));
        Assert.Equal(95000m, await BalanceAsync(party));
    }

    /// <summary>The limit is lowered while a bill is on its way: the post waits for the save and uses the new limit.</summary>
    [Fact]
    public async Task A_limit_changed_meanwhile_counts()
    {
        var party = await CustomerAsync(100000m);
        var draft = await DraftAsync(party, 20000m, 15000m);
        await using var other = Db.OpenClient(Client);
        await other.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await other.ExecuteAsync("UPDATE core.parties SET credit_limit_inr = 10000 WHERE id = @party", new { party }, tx);
        var post = PostAsync(draft);
        await WaitForLocksAsync(1, post);
        await tx.CommitAsync();
        Assert.Equal(5000m, Param(await RefusedAsync(await post, HttpStatusCode.UnprocessableEntity, MessageCodes.UdhaarOverLimit), "over"));
    }

    /// <summary>Paid in full takes no lock on the customer: it posts while another counter holds that row, and writes no account row.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the flag alone, with nothing left to pay, changes nothing
    public async Task A_bill_paid_in_full_never_touches_the_account(bool udhaar)
    {
        var party = await CustomerAsync(100000m);
        var draft = await DraftAsync(party, 20000m, 0m, udhaar: udhaar);
        await using var other = Db.OpenClient(Client);
        await other.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await other.ExecuteAsync("SELECT 1 FROM core.parties WHERE id = @party FOR NO KEY UPDATE", new { party }, tx);

        await DataAsync(await PostAsync(draft).WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(0, await other.ExecuteScalarAsync<int>("SELECT count(*)::int FROM ledger.account_entry WHERE party_id = @party", new { party }, tx));
    }

    [Fact]
    public async Task Posting_again_after_a_lost_answer_writes_one_account_row()
    {
        var party = await CustomerAsync(100000m);
        var draft = await DraftAsync(party, 20000m, 15000m);
        await DataAsync(await PostAsync(draft));
        Assert.True((bool)(await DataAsync(await PostAsync(draft)))["alreadyPosted"]!);
        Assert.Equal(15000m, await BalanceAsync(party));
        var line = Assert.Single((await AccountAsync(party))["lines"]!.AsArray())!;
        Assert.Equal(("BILL", 15000m, Id(draft)), ((string)line["kind"]!, (decimal)line["balance"]!, (long)line["invoiceId"]!));
    }

    [Fact]
    public async Task A_changed_price_is_refused_before_anything_is_owed()
    {
        var party = await CustomerAsync(100000m);
        var draft = await DraftAsync(party, 20000m, 15000m);
        await NewRateAsync(_purity, 6100m, 5900m, from: _clock.GetUtcNow().AddMinutes(-1));
        await RefusedAsync(await PostAsync(draft), HttpStatusCode.Conflict, MessageCodes.BillPriceChanged);
        Assert.Equal(0m, await BalanceAsync(party));
    }

    /// <summary>20:00 UTC on the 14th is 01:30 on the 15th in India: bill, account row and the age of the debt all say the 15th.</summary>
    [Fact]
    public async Task The_day_is_the_indian_one()
    {
        _clock.SetUtcNow(new DateTimeOffset(2027, 6, 14, 20, 0, 0, TimeSpan.Zero));
        var party = await CustomerAsync(100000m);
        await DataAsync(await PostAsync(await DraftAsync(party, 20000m, 15000m)));
        var account = await AccountAsync(party);
        Assert.Equal(("2027-06-15", "2027-06-15", 0),
            ((string)account["lines"]![0]!["day"]!, (string)account["open"]![0]!["since"]!, (int)account["open"]![0]!["days"]!));
    }

    // ---- cash for one bill (section 186), credit included ------------------------------------------------------------------

    [Theory]
    [InlineData(60000, false)]       // 1,50,000 cash credit + 60,000 = 2,10,000 cash for one bill
    [InlineData(50000, false)]       // exactly 2,00,000
    [InlineData(49999.99, true)]
    public async Task Cash_paid_as_an_advance_counts_for_the_bill_that_uses_it(decimal cashNow, bool allowed)
    {
        cashNow = Paise(cashNow);
        var party = await CustomerAsync(100000m, pan: true);
        At(14);
        await ReceiptRowAsync(party, 150000m, "CASH");
        At(17);
        var response = await PostAsync(await DraftAsync(party, 250000m, 250000m - cashNow, mode: "CASH"));
        if (allowed) await DataAsync(response);
        else Assert.Equal(150000m + cashNow, Param(await RefusedAsync(response, HttpStatusCode.UnprocessableEntity, MessageCodes.CashThisBillLimitReached), "total"));
        Assert.Equal(allowed ? 100000m - cashNow : -150000m, await BalanceAsync(party));
    }

    [Fact]
    public async Task An_advance_by_upi_is_no_cash()
    {
        var party = await CustomerAsync(100000m, pan: true);
        await ReceiptRowAsync(party, 150000m, "UPI");
        await DataAsync(await PostAsync(await DraftAsync(party, 250000m, 190000m, mode: "CASH")));
        Assert.Equal(40000m, await BalanceAsync(party));
    }

    // ---- what the screens read ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_brief_shows_balance_limit_age_and_other_records_with_the_same_phone()
    {
        var phone = NewPhone();
        var party = await CustomerAsync(100000m, phone: phone);
        var twin = await CustomerAsync(50000m, phone: $"+91{phone}");
        await OpeningRowAsync(party, 20000m, "2027-03-01");
        await OpeningRowAsync(twin, 45000m);

        var brief = await DataAsync(await _shop.SendJsonAsync($"/api/accounts/{party}/brief", null, _token, HttpMethod.Get));
        Assert.Equal((20000m, 100000m, "2027-03-01"), ((decimal)brief["balance"]!, (decimal)brief["creditLimit"]!, (string)brief["owesSince"]!));
        var same = Assert.Single(brief["samePhone"]!.AsArray())!;
        Assert.Equal(("Draft party", 45000m), ((string)same["name"]!, (decimal)same["balance"]!));

        // Another branch's own record: what it owes, never whose it is (D2).
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE core.parties SET branch_id = @Other WHERE id = @twin", new { Other = Client.OtherBranchId, twin });
        same = Assert.Single((await AccountAsync(party))["samePhone"]!.AsArray())!;
        Assert.Equal((null, 45000m), ((string?)same["name"], (decimal)same["balance"]!));
        Assert.Equal(HttpStatusCode.NotFound, (await _shop.SendJsonAsync($"/api/accounts/{twin}", null, _token, HttpMethod.Get)).StatusCode);
    }

    [Fact]
    public async Task Another_branch_sees_the_whole_account_but_cannot_open_its_bill()
    {
        var party = await CustomerAsync(100000m);
        await DataAsync(await PostAsync(await DraftAsync(party, 20000m, 15000m)));
        var elsewhere = await SignInAsync(RoleLogins.Cashier, Client.HomeBranchId);
        var line = Assert.Single((await AccountAsync(party, elsewhere))["lines"]!.AsArray())!;
        Assert.Equal((15000m, $"DB{_suffix}", null), ((decimal)line["amount"]!, (string)line["branchName"]!, (long?)line["invoiceId"]));
        Assert.NotNull((string?)line["docNo"]);
    }

    [Fact]
    public async Task A_customer_with_a_balance_stays_active()
    {
        var party = await CustomerAsync(0m);
        await OpeningRowAsync(party, 500m);
        var manager = await SignInAsync(RoleLogins.Manager, _branch);
        Assert.Equal(500m, Param(await RefusedAsync(await DeactivateAsync(party, manager), HttpStatusCode.UnprocessableEntity, MessageCodes.PartyHasBalance), "balance"));
        await ReceiptRowAsync(party, 500m, "UPI");
        await DataAsync(await DeactivateAsync(party, manager));
    }

    private async Task<HttpResponseMessage> DeactivateAsync(long id, string token)
    {
        var p = await DataAsync(await _shop.SendJsonAsync($"/api/parties/{id}", null, token, HttpMethod.Get));
        p["isActive"] = false;
        p["panChanged"] = false;
        return await _shop.SendJsonAsync("/api/parties/save", new JsonObject { ["add"] = new JsonArray(), ["update"] = new JsonArray(p.DeepClone()), ["delete"] = new JsonArray() }, token);
    }

    // ---- the database refuses, whatever the API does ----------------------------------------------------------------------

    [Theory]
    [InlineData("UPDATE ledger.account_entry SET amount = 1")]
    [InlineData("DELETE FROM ledger.account_entry")]
    [InlineData("TRUNCATE ledger.account_entry CASCADE")]
    [InlineData("UPDATE ledger.receipt SET amount = 1")]
    [InlineData("DELETE FROM ledger.receipt")]
    [InlineData("DELETE FROM ledger.receipt_bill")]
    public async Task Account_rows_and_receipts_never_change(string sql)
    {
        var party = await CustomerAsync(1000m);
        await OpeningRowAsync(party, 100m);
        await ReceiptRowAsync(party, 50m, "UPI", named: true);
        await DbRefusesAsync("42501", sql); // caratflow_app has no right at all
        await DbRefusesAsync("CFL01", sql, owner: true);
    }

    [Fact]
    public async Task The_database_checks_role_limit_opening_and_correction_by_itself()
    {
        var party = await CustomerAsync(1000m);
        var row = $"INSERT INTO ledger.account_entry (party_id, branch_id, business_day, kind, amount, owed_since, corrects_id, note) VALUES ({party}, @_branch, '2027-06-14', ";
        await DbRefusesAsync("CFL02", row + "'OPENING', 100, '2027-06-14', NULL, NULL)");            // a cashier
        await DbRefusesAsync("CFL02", row + "'OPENING', 100, '2027-06-14', NULL, NULL)", user: "");  // nobody
        await OpeningRowAsync(party, 100m);
        await DbRefusesAsync("CFL04", row + "'OPENING', 200, '2027-06-14', NULL, NULL)", user: Owner);
        await using var conn = Db.OpenClient(Client);
        var first = await conn.ExecuteScalarAsync<long>("SELECT id FROM ledger.account_entry WHERE party_id = @party", new { party });
        await DbRefusesAsync("CFL03", row + $"'OPENING', -99, NULL, {first}, 'x')", user: Owner);
        // A receipt without its account row, and a BILL row without its bill's balance (over the limit comes first).
        await DbRefusesAsync("CFL05", ReceiptSql(party, "IN", 10));
        await DbRefusesAsync("CFL02", ReceiptSql(party, "OUT", 10));
        var draft = await DraftAsync(party, 20000m, 500m);
        var bill = $"INSERT INTO ledger.account_entry (party_id, branch_id, business_day, kind, amount, invoice_id) VALUES ({party}, @_branch, '2027-06-14', 'BILL', ";
        await DbRefusesAsync("CFL06", bill + $"901, {Id(draft)})");
        await DbRefusesAsync("CFV02", bill + $"500, {Id(draft)})");
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------

    private const string Owner = RoleLogins.Owner; // the provisioned owner's user id is the login itself
    private static DateTimeOffset Ist(int day, int hour) => new DateTimeOffset(2027, 6, day, hour, 0, 0, TimeSpan.FromMinutes(330)).ToUniversalTime();
    private void At(int day, int hour = 10) => _clock.SetUtcNow(Ist(day, hour));
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().ToOffset(TimeSpan.FromMinutes(330)).DateTime);
    /// <summary>An attribute can hold only a double; its exact value has more than 2 decimals.</summary>
    private static decimal Paise(decimal fromDouble) => Math.Round(fromDouble, 2, MidpointRounding.AwayFromZero);
    private static long Id(JsonNode bill) => (long)bill["id"]!;
    private static decimal Param(ApiMessage message, string name) => ((JsonElement)message.Params![name]!).GetDecimal();
    private static string NewPhone() => $"9{Random.Shared.NextInt64(100_000_000, 1_000_000_000)}";

    private async Task<long> CustomerAsync(decimal limit, bool pan = false, string? phone = null)
    {
        var id = await NewPartyAsync("24", null, pan, phone ?? NewPhone());
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE core.parties SET credit_limit_inr = @limit WHERE id = @id", new { id, limit });
        return id;
    }

    /// <summary>A bill of exactly <paramref name="net"/> rupees, <paramref name="rest"/> of it unpaid.</summary>
    private async Task<JsonNode> SaveAsync(long? party, decimal net, decimal rest, string mode = "UPI", bool udhaar = true, string? token = null)
    {
        // 1 g of 6,000 and a making charge that brings the bill to the wanted amount after 3% GST and rounding to a rupee.
        var tag = await NewTagAsync(1m, making: Math.Round(net / 1.03m, 2, MidpointRounding.AwayFromZero) - 6000m);
        var paid = net - rest;
        var bill = await OkAsync("save", new
        {
            partyId = party, custName = "Asha", custAddress = "2 Station Road", restOnUdhaar = udhaar,
            lines = new[] { new { tagId = tag, tagRowVersion = 1 } },
            payments = paid == 0 ? [] : new[] { new { mode, amount = paid, reference = mode == "CASH" ? null : "REF1" } },
        }, _shop, token);
        Assert.Equal(net, (decimal)bill["bill"]!["totals"]!["netPayable"]!);
        return bill;
    }

    private async Task<JsonNode> DraftAsync(long party, decimal net, decimal rest, string mode = "UPI", bool udhaar = true, string? token = null) =>
        (await SaveAsync(party, net, rest, mode, udhaar, token))["bill"]!;

    private Task<HttpResponseMessage> PostAsync(JsonNode draft, string? token = null) =>
        _shop.SendJsonAsync($"{Base}/{Id(draft)}/post", new { rowVersion = (int)draft["rowVersion"]! }, token ?? _token);

    private async Task<JsonNode> AccountAsync(long party, string? token = null) =>
        await DataAsync(await _shop.SendJsonAsync($"/api/accounts/{party}", null, token ?? _token, HttpMethod.Get));

    private async Task<decimal> BalanceAsync(long party) => (decimal)(await AccountAsync(party))["balance"]!;

    /// <summary>An opening balance written by raw SQL as the owner user.</summary>
    private async Task OpeningRowAsync(long party, decimal amount, string since = "2027-06-01")
    {
        await using var conn = Db.OpenClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx, Owner);
        await conn.ExecuteAsync("""
            INSERT INTO ledger.account_entry (party_id, branch_id, business_day, kind, amount, owed_since)
            VALUES (@party, @_branch, @Today, 'OPENING', @amount, @since::date)
            """, new { party, _branch, Today, amount, since }, tx);
        await tx.CommitAsync();
    }

    private string ReceiptSql(long party, string direction, decimal amount, string mode = "UPI") => $"""
        INSERT INTO ledger.receipt (branch_id, receipt_no, fiscal_year, receipt_date, party_id, party_name, direction, mode, amount, reference, note, receipt_key)
        VALUES (@_branch, '{_prefix}/R2728/{Random.Shared.Next(500000, 999999):D6}', 2027, '{Today:yyyy-MM-dd}', {party}, 'Draft party', '{direction}', '{mode}',
                {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}, 'R', 'n', gen_random_uuid()) RETURNING id
        """;

    /// <summary>A receipt written by raw SQL, on account or for the customer's first row.</summary>
    private async Task ReceiptRowAsync(long party, decimal amount, string mode, bool named = false)
    {
        await using var conn = Db.OpenClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx);
        var id = await conn.ExecuteScalarAsync<long>(ReceiptSql(party, "IN", amount, mode), new { _branch }, tx);
        await conn.ExecuteAsync("""
            INSERT INTO ledger.account_entry (party_id, branch_id, business_day, kind, amount, receipt_id) VALUES (@party, @_branch, @Today, 'RECEIPT', -@amount, @id)
            """, new { party, _branch, Today, amount, id }, tx);
        if (named)
            await conn.ExecuteAsync("INSERT INTO ledger.receipt_bill SELECT @id, min(id), @amount FROM ledger.account_entry WHERE party_id = @party", new { id, amount, party }, tx);
        await tx.CommitAsync();
    }

    private Task ActAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? user = null) =>
        conn.ExecuteAsync("SELECT set_config('app.current_user_id', @U, true)", new { U = user ?? Client.UserId }, tx);

    /// <summary>As the app login or the owner login, never committed; the deferred checks are run at the end.</summary>
    private async Task DbRefusesAsync(string state, string sql, bool owner = false, string? user = null)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsync(conn, tx, user);
        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await conn.ExecuteAsync(sql, new { _branch }, tx);
            await conn.ExecuteAsync("SET CONSTRAINTS ALL IMMEDIATE", transaction: tx);
        });
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }

    /// <param name="more">Other messages may come with it.</param>
    private static async Task<ApiMessage> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code, bool more = false)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var messages = (await response.ReadAsync<object>()).Messages;
        if (!more) Assert.Single(messages);
        var message = messages[0];
        Assert.Equal(code, message.Code);
        Assert.NotEqual(code, message.Text); // it has a seeded text
        Assert.DoesNotContain("{{", message.Text);
        return message;
    }

    /// <summary>Holds the customer's row until every call waits for a lock, each started after the one before it: they are served in that order.</summary>
    private async Task<HttpResponseMessage[]> WhilePartyLockedAsync(long party, params Func<Task<HttpResponseMessage>>[] calls)
    {
        await using var blocker = Db.OpenClient(Client);
        await blocker.OpenAsync();
        await using var tx = await blocker.BeginTransactionAsync();
        await blocker.ExecuteAsync("SELECT 1 FROM core.parties WHERE id = @party FOR UPDATE", new { party }, tx);
        var running = new List<Task<HttpResponseMessage>>();
        foreach (var call in calls)
        {
            running.Add(call());
            await WaitForLocksAsync(running.Count, [.. running]);
        }
        await tx.RollbackAsync();
        return await Task.WhenAll(running);
    }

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
}
