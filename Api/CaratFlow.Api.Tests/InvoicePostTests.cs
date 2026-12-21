using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Core.Clients.Cli;
using CaratFlow.Api.Tests.Billing;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.Time.Testing;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Posting a draft (D18) through the endpoint, with the API running as <c>caratflow_app</c> (D17).
/// The concurrency tests are deterministic: a test connection holds a row lock until pg_stat_activity shows every post
/// waiting, so they always take the wait-then-look-again path, never a lucky one.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class InvoicePostTests(PostgresFixture db) : InvoiceTestBase(db)
{
    // ---- one bill ----------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(GoldenBillTests.Files), MemberType = typeof(GoldenBillTests))]
    public async Task A_golden_bill_is_posted_to_the_same_paisa(string file)
    {
        var (request, expected) = await PrepareGoldenAsync(file);
        var body = JsonSerializer.SerializeToNode(request, JsonSerializerOptions.Web)!;
        // Above 2 lakh the law wants a PAN, so that bill's customer is a party with one.
        if ((decimal)expected["totals"]!["invoiceTotal"]! > 200000m) body["partyId"] = await NewPartyAsync("24", null, pan: true);
        // Golden bill 6 is re-valued at one buy rate (see PrepareGoldenAsync): its last payment follows the new total.
        var net = (decimal)expected["totals"]!["netPayable"]!;
        var last = body["payments"]!.AsArray()[^1]!;
        last["amount"] = (decimal)last["amount"]! + net - (decimal)expected["totals"]!["paidTotal"]!;
        expected["totals"]!["paidTotal"] = net;

        var draft = await SaveAsync(body);
        var posted = await PostOkAsync(draft);

        Assert.False((bool)posted["alreadyPosted"]!);
        var bill = posted["bill"]!;
        AssertMatches(expected, bill);
        AssertMatches(expected, await GetAsync(Id(draft)));
        Assert.Equal(("POSTED", Number(1)), ((string)bill["status"]!, (string)bill["invoiceNo"]!));
        Assert.All(bill["lines"]!.AsArray(), l => Assert.Equal(1, (int)l!["tagRowVersion"]!)); // as scanned, not as claimed
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(["SOLD"], await conn.QueryAsync<string>(
            "SELECT DISTINCT t.status FROM sales.invoice_line l JOIN inventory.tag t ON t.id = l.tag_id WHERE l.invoice_id = @Id", new { Id = Id(draft) }));
        Assert.Equal(Client.UserId, await conn.ExecuteScalarAsync<string>("SELECT updated_by FROM sales.invoice WHERE id = @Id", new { Id = Id(draft) }));
    }

    [Fact]
    public async Task Posting_again_returns_the_same_bill_and_takes_no_number()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        var first = await PostOkAsync(draft);
        var again = await PostOkAsync(draft); // the retry still sends the draft's version

        Assert.Equal((false, true), ((bool)first["alreadyPosted"]!, (bool)again["alreadyPosted"]!));
        Assert.True(JsonNode.DeepEquals(first["bill"], again["bill"]));
        Assert.Equal(1, await LastNumberAsync());
    }

    [Fact]
    public async Task A_draft_of_another_branch_is_not_found()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        var other = await SignInAsync(RoleLogins.Owner, Client.HomeBranchId); // even the owner, at another branch
        await AssertRefusedAsync(await PostAsync(draft, other), HttpStatusCode.NotFound, MessageCodes.NotFound);

        await PostOkAsync(draft);
        await AssertRefusedAsync(await PostAsync(draft, other), HttpStatusCode.NotFound, MessageCodes.NotFound); // nor shown once posted
    }

    [Fact]
    public async Task A_draft_saved_by_someone_else_meanwhile_is_not_posted()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        await AssertRefusedAsync(await SendPostAsync(Id(draft), Version(draft) - 1, _token), HttpStatusCode.Conflict, MessageCodes.ConcurrencyConflict);
        await AssertRefusedAsync(await SendPostAsync(Id(draft), null, _token), HttpStatusCode.UnprocessableEntity, MessageCodes.FieldRequired);
    }

    [Fact]
    public async Task The_lines_keep_the_scan_order_though_tags_are_claimed_by_id()
    {
        var (a, b) = (await NewTagAsync(2m), await NewTagAsync(3m));
        var bill = (await PostOkAsync(await PaidDraftAsync(b, a)))["bill"]!;
        Assert.Equal([(1, b), (2, a)], LineTags(bill));
        Assert.Equal([3m, 2m], bill["lines"]!.AsArray().Select(l => (decimal)l!["grossWt"]!)); // each with its own weights
    }

    // ---- the price the customer was shown ------------------------------------------------------------------------

    [Fact]
    public async Task A_new_rate_refuses_the_post_until_the_draft_is_saved_again()
    {
        var tag = await NewTagAsync(2m); // 12,100 + GST = 12,463
        var draft = await PaidDraftAsync(tag);
        await NewRateAsync(_purity, 6100m, 6000m, DateTimeOffset.UtcNow.AddSeconds(-5));

        var message = await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.Conflict, MessageCodes.BillPriceChanged);
        Assert.Equal((12463m, 12669m), (Param(message, "oldNet"), Param(message, "newNet"))); // 12,300 + GST
        Assert.Equal(("IN_STOCK", 1), await TagAsync(tag));
        await AssertUnchangedAsync(draft);

        var again = await PaidDraftAsync([tag], draft: draft);
        Assert.Equal(12669m, (decimal)(await PostOkAsync(again))["bill"]!["totals"]!["netPayable"]!);
    }

    [Fact]
    public async Task The_same_rate_entered_again_is_not_a_price_change()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        await NewRateAsync(_purity, 6000m, 5900m, DateTimeOffset.UtcNow.AddSeconds(-5)); // the next morning's entry
        var bill = (await PostOkAsync(draft))["bill"]!;
        // The posted bill names the rate row that was in force when it was posted.
        Assert.NotEqual((long)draft["lines"]![0]!["dailyRateId"]!, (long)bill["lines"]![0]!["dailyRateId"]!);
    }

    [Fact]
    public async Task A_changed_tax_rule_refuses_the_post()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE core.tax_rules SET cgst_percent = 2.5, sgst_percent = 2.5, igst_percent = 5 WHERE code = 'GST_3_JEWELLERY'");
        try
        {
            await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.Conflict, MessageCodes.BillPriceChanged);
        }
        finally
        {
            await conn.ExecuteAsync("UPDATE core.tax_rules SET cgst_percent = 1.5, sgst_percent = 1.5, igst_percent = 3 WHERE code = 'GST_3_JEWELLERY'"); // shared database
        }
    }

    /// <summary>The total stays the same; only CGST + SGST becomes IGST. The bill still isn't the one that was shown.</summary>
    [Fact]
    public async Task A_party_that_moved_to_another_state_refuses_the_post()
    {
        var party = await NewPartyAsync("24", null);
        var draft = await PaidDraftAsync([await NewTagAsync(2m)], extra: new { partyId = party });
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE core.parties SET state_code = '27' WHERE id = @party", new { party });
        await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.Conflict, MessageCodes.BillPriceChanged);
    }

    [Fact]
    public async Task A_tag_edited_after_the_scan_refuses_the_post()
    {
        var tag = await NewTagAsync(2m);
        var draft = await PaidDraftAsync(tag);
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE inventory.tag SET making_value = 999 WHERE id = @tag", new { tag });
        await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.Conflict, MessageCodes.TagChangedSinceScan);
        await AssertUnchangedAsync(draft);
    }

    // ---- refusals ------------------------------------------------------------------------------------------------

    /// <summary>Net payable is 12,463. The database would let a party owe the rest (112); the service doesn't yet.</summary>
    [Theory]
    [InlineData(12462, false)]
    [InlineData(12464, false)]
    [InlineData(12462, true)]
    public async Task The_bill_must_be_paid_exactly(int paid, bool withParty)
    {
        var tag = await NewTagAsync(2m);
        var draft = await SaveAsync(new
        {
            partyId = withParty ? await NewPartyAsync("24", null) : (long?)null,
            lines = new[] { new { tagId = tag, tagRowVersion = 1 } }, payments = new[] { new { mode = "CARD", amount = paid } },
        });
        var message = await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.UnprocessableEntity, MessageCodes.BillNotFullyPaid);
        Assert.Equal((12463m, (decimal)paid, "payments"), (Param(message, "net"), Param(message, "paid"), message.Field));
        Assert.Equal(("IN_STOCK", 1), await TagAsync(tag));
    }

    [Fact]
    public async Task Old_gold_worth_more_than_the_bill_is_refused()
    {
        await NewRateAsync(await FineGoldAsync(), 6550m, 6500m);
        var draft = await SaveAsync(new
        {
            lines = new[] { new { tagId = await NewTagAsync(2m), tagRowVersion = 1 } },
            oldGold = new[] { new { description = "Old chain", metalType = "GOLD", grossWt = 10m, touchPercent = 90m } },
        });
        var message = await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.UnprocessableEntity, MessageCodes.OldGoldExceedsBill);
        Assert.Equal(46037m, Param(message, "excess")); // 9 g × 6500 − 12,463
    }

    [Fact]
    public async Task Pan_and_buyer_details_are_refusals_and_all_reported()
    {
        var tag = await NewTagAsync(35m); // 2.1 lakh + GST
        var draft = await PaidDraftAsync(tag);
        var response = await PostAsync(draft);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            [(MessageCodes.PanRequired, "pan"), (MessageCodes.BuyerDetailsRequired, "custName"), (MessageCodes.BuyerDetailsRequired, "custAddress")],
            (await response.ReadAsync<object>()).Messages.Select(m => (m.Code, m.Field)));
        Assert.Equal(("IN_STOCK", 1), await TagAsync(tag));
        await AssertUnchangedAsync(draft);

        // A party with a PAN and full details may buy it.
        await PostOkAsync(await PaidDraftAsync([tag], extra: new { partyId = await NewPartyAsync("24", null, pan: true) }, draft: draft));
    }

    [Fact]
    public async Task Fifty_thousand_in_cash_needs_a_phone_or_a_party()
    {
        var tag = await NewTagAsync(10m);
        var draft = await PaidDraftAsync([tag], cash: 50000m, extra: Buyer(phone: null));
        var message = await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.UnprocessableEntity, MessageCodes.CashNeedsPhone);
        Assert.Equal("custPhone", message.Field);
        await PostOkAsync(await PaidDraftAsync([tag], cash: 49999m, extra: Buyer(phone: null), draft: draft));
    }

    [Fact]
    public async Task A_branch_without_a_prefix_gets_a_clear_error()
    {
        await SetPrefixAsync(null);
        var tag = await NewTagAsync(2m);
        var draft = await PaidDraftAsync(tag);
        await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.UnprocessableEntity, MessageCodes.InvoicePrefixMissing);
        Assert.Equal(("IN_STOCK", 1), await TagAsync(tag));

        await SetPrefixAsync(_prefix);
        await PostOkAsync(draft);

        async Task SetPrefixAsync(string? prefix)
        {
            await using var conn = Db.OpenClient(Client);
            await conn.ExecuteAsync("UPDATE core.branches SET invoice_prefix = @prefix WHERE id = @_branch", new { prefix, _branch });
        }
    }

    [Fact]
    public async Task Number_999999_is_the_last_one()
    {
        await PostOkAsync(await PaidDraftAsync(await NewTagAsync(2m)));
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE sales.invoice_number_series SET last_no = 999998 WHERE branch_id = @_branch", new { _branch });

        Assert.Equal(Number(999999), (string)(await PostOkAsync(await PaidDraftAsync(await NewTagAsync(2m))))["bill"]!["invoiceNo"]!);
        var tag = await NewTagAsync(2m);
        await AssertRefusedAsync(await PostAsync(await PaidDraftAsync(tag)), HttpStatusCode.UnprocessableEntity, MessageCodes.InvoiceSeriesFull);
        Assert.Equal(("IN_STOCK", 1), await TagAsync(tag));
    }

    // ---- the check at COMMIT ---------------------------------------------------------------------------------------

    /// <summary>
    /// The service never gets these wrong, so a trigger (only for this test's branch) breaks the bill behind its back.
    /// The deferred check then fails at COMMIT, outside every repository, after the number was taken.
    /// </summary>
    [Theory]
    [InlineData("BEFORE UPDATE ON sales.invoice FOR EACH ROW WHEN (NEW.status = 'POSTED' AND NEW.branch_id = {0})",
        "NEW.paid_total := NEW.paid_total - 0.01;", 422, MessageCodes.InvoiceTotalsMismatch)] // CFV01
    [InlineData("BEFORE INSERT ON inventory.stock_movement FOR EACH ROW WHEN (NEW.movement_type = 'SALE' AND NEW.from_branch_id = {0})",
        "NEW.ref_doc_id := 0;", 409, MessageCodes.InvoiceTagNotClaimed)] // CFV03
    public async Task A_failure_at_commit_has_a_clear_code_and_leaves_no_gap(string trigger, string change, int status, string code)
    {
        var tag = await NewTagAsync(2m);
        var draft = await PaidDraftAsync(tag);
        await using var conn = Db.OpenClient(Client);
        var name = $"test_break_{_suffix.ToLowerInvariant()}";
        // DDL takes no parameters: the parts are this test's own text, and the branch id is a number.
        await conn.ExecuteAsync($"""
            CREATE FUNCTION public.{name}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN {change} RETURN NEW; END $$;
            CREATE TRIGGER {name} {string.Format(trigger, _branch)} EXECUTE FUNCTION public.{name}();
            """);
        try
        {
            await AssertRefusedAsync(await PostAsync(draft), (HttpStatusCode)status, code);
        }
        finally
        {
            await conn.ExecuteAsync($"DROP FUNCTION public.{name}() CASCADE");
        }
        await AssertUnchangedAsync(draft);
        Assert.Equal(("IN_STOCK", 1), await TagAsync(tag));

        Assert.Equal(Number(1), (string)(await PostOkAsync(draft))["bill"]!["invoiceNo"]!); // the number came back
    }

    /// <summary>CFV02 needs no trick: old gold too light to be worth anything, and nothing sold, is a bill of 0 without lines.</summary>
    [Fact]
    public async Task A_bill_without_lines_is_refused_at_commit()
    {
        await NewRateAsync(await FineGoldAsync(), 6550m, 6500m);
        var draft = await SaveAsync(new { oldGold = new[] { new { description = "Dust", metalType = "GOLD", grossWt = 0.001m, touchPercent = 1m } } });
        await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.UnprocessableEntity, MessageCodes.InvoiceIncomplete);
        await AssertUnchangedAsync(draft);
        Assert.Null(await LastNumberAsync());
    }

    // ---- the financial year -----------------------------------------------------------------------------------------

    /// <summary>31 March 20:00 UTC is 1 April 01:30 in India: a new financial year and a new series.</summary>
    [Fact]
    public async Task On_31_march_at_20_00_utc_the_new_financial_year_starts_at_000001()
    {
        var utc = DateTime.UtcNow;
        var year = utc.Month > 3 ? utc.Year + 1 : utc.Year;
        var march = new DateTimeOffset(year, 3, 31, 18, 0, 0, TimeSpan.Zero); // 23:30 IST
        // The clock is ahead of real time, so the token is issued on the real one.
        var (token, _) = new JwtTokenService(new JwtOptions { SigningKey = CaratFlowApp.SigningKey }, TimeProvider.System)
            .Issue(Client.Id, Client.Code, Client.UserId, _branch);
        var clock = new FakeTimeProvider(march);
        await using var app = Db.CreateClockedApp(clock);
        var http = app.CreateClient();
        var (before, after) = (await PaidDraftAsync(await NewTagAsync(2m)), await PaidDraftAsync(await NewTagAsync(2m)));

        var last = (await PostOkAsync(before, token, http))["bill"]!;
        clock.SetUtcNow(march.AddHours(2));
        var first = (await PostOkAsync(after, token, http))["bill"]!;

        Assert.Equal(($"{year}-03-31", $"{_prefix}/{(year - 1) % 100:D2}{year % 100:D2}/000001"), ((string)last["invoiceDate"]!, (string)last["invoiceNo"]!));
        Assert.Equal(($"{year}-04-01", $"{_prefix}/{year % 100:D2}{(year + 1) % 100:D2}/000001"), ((string)first["invoiceDate"]!, (string)first["invoiceNo"]!));
    }

    // ---- two posts at once --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Of_two_drafts_with_one_tag_the_first_post_wins_and_the_other_stays_as_it_was()
    {
        var tag = await NewTagAsync(2m);
        var (winner, loser) = (await PaidDraftAsync(tag), await PaidDraftAsync(tag));

        var responses = await PostWhileLockedAsync(TagLock, tag, () => PostAsync(winner), () => PostAsync(loser));

        Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
        await AssertRefusedAsync(responses[1], HttpStatusCode.Conflict, MessageCodes.TagNotAvailable);
        await AssertUnchangedAsync(loser);
        Assert.Equal(1, await LastNumberAsync());
    }

    /// <summary>
    /// If tags were claimed in scan order, bill 2 would hold the second tag while waiting for the first, and bill 1 the
    /// other way round: a deadlock, and one post answers 500.
    /// </summary>
    [Fact]
    public async Task Two_bills_with_two_tags_in_opposite_order_do_not_deadlock()
    {
        var (a, b) = (await NewTagAsync(2m), await NewTagAsync(3m));
        var (first, second) = (await PaidDraftAsync(a, b), await PaidDraftAsync(b, a));

        var responses = await PostWhileLockedAsync(TagLock, a, () => PostAsync(first), () => PostAsync(second));

        Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
        await AssertRefusedAsync(responses[1], HttpStatusCode.Conflict, MessageCodes.TagNotAvailable);
    }

    [Fact]
    public async Task Posting_one_draft_twice_at_once_gives_one_bill()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));

        var responses = await PostWhileLockedAsync("SELECT 1 FROM sales.invoice WHERE id = @id FOR UPDATE", Id(draft),
            () => PostAsync(draft), () => PostAsync(draft));

        var (first, second) = (await DataAsync(responses[0]), await DataAsync(responses[1]));
        Assert.Equal((false, true), ((bool)first["alreadyPosted"]!, (bool)second["alreadyPosted"]!));
        Assert.True(JsonNode.DeepEquals(first["bill"], second["bill"]));
        Assert.Equal(1, await LastNumberAsync());
    }

    // ---- cash per person per day (section 186) ---------------------------------------------------------------------------

    /// <summary>
    /// The first post holds the cash lock and waits for its tag. The second has another tag, so the only thing it can be
    /// waiting for is the cash lock; without it, both would see 0 taken today and both would pass.
    /// </summary>
    [Theory]
    [InlineData(false, "{0}", "{0}")]
    [InlineData(true, "{0}", "{0}")]
    [InlineData(false, "{0}", "+91 {0}")] // one phone, typed differently
    [InlineData(true, "0{0}", "91{0}")]
    public async Task Two_counters_cannot_take_120000_each_from_one_phone(bool twoBranches, string phone1, string phone2)
    {
        var phone = NewPhone('9');
        var (branch, token) = (_branch, _token);
        if (twoBranches)
        {
            branch = await NewBranchAsync($"DO{_suffix}", "24", NewPrefix());
            await NewRateAsync(_purity, 6000m, 5900m, branch: branch);
            token = await SignInAsync(RoleLogins.Cashier, branch);
        }
        var (tag, otherTag) = (await NewTagAsync(20m), await NewTagAsync(20m, branch: branch));
        var first = await PaidDraftAsync([tag], cash: 120000m, extra: Buyer(string.Format(phone1, phone)));
        var second = await PaidDraftAsync([otherTag], cash: 120000m, extra: Buyer(string.Format(phone2, phone)), token: token);

        var responses = await PostWhileLockedAsync(TagLock, tag, () => PostAsync(first), () => PostAsync(second, token));

        Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
        var message = await AssertRefusedAsync(responses[1], HttpStatusCode.UnprocessableEntity, MessageCodes.CashLimitReached);
        Assert.Equal((120000m, 120000m), (Param(message, "earlier"), Param(message, "cash")));
        Assert.Equal(("IN_STOCK", 1), await TagAsync(otherTag));

        // 79,999 more keeps the day at 1,99,999.
        await PostOkAsync(await PaidDraftAsync([otherTag], cash: 79999m, extra: Buyer(phone), draft: second, token: token), token);
    }

    /// <summary>A party's cash counts together with what the same phone paid as a walk-in, and still after its phone changed.</summary>
    [Fact]
    public async Task Cash_is_added_up_by_party_or_phone()
    {
        var phone = NewPhone('8');
        var party = await NewPartyAsync("24", null, phone: phone);
        await PostOkAsync(await PaidDraftAsync([await NewTagAsync(20m)], cash: 100000m, extra: new { partyId = party }));

        var walkIn = await PaidDraftAsync([await NewTagAsync(20m)], cash: 100000m, extra: Buyer(phone));
        await AssertRefusedAsync(await PostAsync(walkIn), HttpStatusCode.UnprocessableEntity, MessageCodes.CashLimitReached);

        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("UPDATE core.parties SET phone = @New WHERE id = @party", new { New = NewPhone('7'), party });
        var sameParty = await PaidDraftAsync([await NewTagAsync(20m)], cash: 100000m, extra: new { partyId = party });
        await AssertRefusedAsync(await PostAsync(sameParty), HttpStatusCode.UnprocessableEntity, MessageCodes.CashLimitReached);

        // Someone else is not affected, and a bill without cash never is.
        await PostOkAsync(await PaidDraftAsync([await NewTagAsync(20m)], cash: 100000m, extra: Buyer(NewPhone('6'))));
        await PostOkAsync(await PaidDraftAsync([await NewTagAsync(20m)], extra: Buyer(phone)));
    }

    // ---- client set-branch-state against a post ------------------------------------------------------------------------------

    /// <summary>The command starts while a post is on its way to COMMIT. It must wait, and then see the posted bill.</summary>
    [Fact]
    public async Task The_branch_state_cannot_change_under_a_running_post()
    {
        var tag = await NewTagAsync(2m);
        var draft = await PaidDraftAsync(tag);
        var error = new StringWriter();
        var context = new CliContext(Db.ControlConnectionString, Db.ClientTemplate, new StringWriter(), error, TextReader.Null, TimeProvider.System);

        HttpResponseMessage? posted = null;
        var exit = 0;
        await RunWhileLockedAsync(TagLock, tag,
            async () => posted = await PostAsync(draft),
            async () => exit = await CaratFlowCli.RunAsync(
                ["client", "set-branch-state", "--client", Client.Code, "--branch", $"DB{_suffix}", "--state-code", "27"], context));

        Assert.Equal(HttpStatusCode.OK, posted!.StatusCode);
        Assert.Equal(CaratFlowCli.ExitFailed, exit);
        Assert.Contains("1 posted bill", error.ToString());
        await using var conn = Db.OpenClient(Client);
        Assert.Equal("24", await conn.ExecuteScalarAsync<string>("SELECT state_code FROM core.branches WHERE id = @_branch", new { _branch }));
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------------

    private const string TagLock = "SELECT 1 FROM inventory.tag WHERE id = @id FOR UPDATE";

    private static long Id(JsonNode bill) => (long)bill["id"]!;
    private static int Version(JsonNode bill) => (int)bill["rowVersion"]!;

    /// <summary>A random 10-digit number: the cash of a day is added up over the whole shared database.</summary>
    private static string NewPhone(char first) => $"{first}{Random.Shared.NextInt64(100_000_000, 1_000_000_000)}";

    /// <summary>This branch's number in today's (India) financial year.</summary>
    private string Number(int no)
    {
        var ist = DateTime.UtcNow.AddMinutes(330);
        var year = ist.Month > 3 ? ist.Year : ist.Year - 1;
        return $"{_prefix}/{year % 100:D2}{(year + 1) % 100:D2}/{no:D6}";
    }

    private static object Buyer(string? phone) => new { custName = "Asha", custAddress = "2 Station Road", custPhone = phone };

    private async Task<JsonNode> SaveAsync(object body, string? token = null) => (await OkAsync("save", body, token: token))["bill"]!;

    private Task<JsonNode> PaidDraftAsync(params long[] tags) => PaidDraftAsync(tags, cash: 0m);

    /// <summary>A draft paid in full: <paramref name="cash"/>, and the rest by card.</summary>
    /// <param name="extra">More fields of the request, e.g. the customer.</param>
    /// <param name="draft">Set: saves this draft again.</param>
    private async Task<JsonNode> PaidDraftAsync(long[] tags, decimal cash = 0m, object? extra = null, JsonNode? draft = null, string? token = null)
    {
        var body = JsonSerializer.SerializeToNode(extra ?? new { }, JsonSerializerOptions.Web)!;
        body["lines"] = JsonSerializer.SerializeToNode(tags.Select(t => new { tagId = t, tagRowVersion = 1 }));
        if (draft is not null) (body["id"], body["rowVersion"]) = (Id(draft), Version(draft));
        var net = (decimal)(await OkAsync("calculate", body, token: token))["bill"]!["totals"]!["netPayable"]!;
        var payments = new[] { new { mode = "CASH", amount = cash }, new { mode = "CARD", amount = net - cash } };
        body["payments"] = JsonSerializer.SerializeToNode(payments.Where(p => p.amount > 0));
        return await SaveAsync(body, token);
    }

    private Task<HttpResponseMessage> SendPostAsync(long id, int? rowVersion, string token, HttpClient? http = null) =>
        (http ?? _http).SendJsonAsync($"{Base}/{id}/post", new { rowVersion }, token);

    private Task<HttpResponseMessage> PostAsync(JsonNode draft, string? token = null, HttpClient? http = null) =>
        SendPostAsync(Id(draft), Version(draft), token ?? _token, http);

    private async Task<JsonNode> PostOkAsync(JsonNode draft, string? token = null, HttpClient? http = null) =>
        await DataAsync(await PostAsync(draft, token, http));

    /// <summary>Exactly one message, with a seeded text whose placeholders were all filled in.</summary>
    private static async Task<ApiMessage> AssertRefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var message = Assert.Single((await response.ReadAsync<object>()).Messages);
        Assert.Equal(code, message.Code);
        if (code != MessageCodes.NotFound) Assert.NotEqual(code, message.Text); // NOT_FOUND has no seeded text yet
        Assert.DoesNotContain("{{", message.Text);
        return message;
    }

    private static decimal Param(ApiMessage message, string name) => ((JsonElement)message.Params![name]!).GetDecimal();

    /// <summary>The draft is exactly as it was saved: same version, lines and payments, still DRAFT.</summary>
    private async Task AssertUnchangedAsync(JsonNode draft)
    {
        var now = await GetAsync(Id(draft));
        Assert.True(JsonNode.DeepEquals(draft, now), $"saved: {draft.ToJsonString()}\nnow:   {now.ToJsonString()}");
    }

    private async Task<(string Status, int Version)> TagAsync(long id)
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.QuerySingleAsync<(string, int)>("SELECT status, row_version FROM inventory.tag WHERE id = @id", new { id });
    }

    private async Task<int?> LastNumberAsync()
    {
        await using var conn = Db.OpenClient(Client);
        return await conn.ExecuteScalarAsync<int?>("SELECT last_no FROM sales.invoice_number_series WHERE branch_id = @_branch", new { _branch });
    }

    private async Task<HttpResponseMessage[]> PostWhileLockedAsync(string lockSql, long id, params Func<Task<HttpResponseMessage>>[] posts)
    {
        var responses = new HttpResponseMessage[posts.Length];
        await RunWhileLockedAsync(lockSql, id, posts.Select((post, i) => (Func<Task>)(async () => responses[i] = await post())).ToArray());
        return responses;
    }

    /// <summary>
    /// Takes the lock, starts each piece of work once the one before it is proven to be waiting for a lock
    /// (pg_stat_activity), then releases ours: PostgreSQL serves them in the order they came.
    /// </summary>
    private async Task RunWhileLockedAsync(string lockSql, long id, params Func<Task>[] work)
    {
        await using var blocker = Db.OpenClient(Client);
        await blocker.OpenAsync();
        await using var tx = await blocker.BeginTransactionAsync();
        await blocker.ExecuteAsync(lockSql, new { id }, tx);

        await using var monitor = Db.OpenClient(Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var running = new List<Task>();
        foreach (var start in work)
        {
            running.Add(start());
            while (await monitor.ExecuteScalarAsync<int>(
                       "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < running.Count)
            {
                Assert.False(running.Any(r => r.IsCompleted), "A post finished without waiting for the lock.");
                await Task.Delay(10, timeout.Token);
            }
        }
        await tx.RollbackAsync();
        await Task.WhenAll(running);
    }
}
