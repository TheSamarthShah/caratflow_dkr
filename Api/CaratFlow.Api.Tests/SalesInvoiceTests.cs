using System.Net;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Sales invoices (migration 112, D18) against the real database, connected as <c>caratflow_app</c> (D17): the POST
/// order, the check at COMMIT (CFV01-03), the number series, the D6 guards and the claim's row_version check.
/// The owner login only creates test data. Each test gets its own branch, so its number series starts at 000001.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SalesInvoiceTests(PostgresFixture db) : IAsyncLifetime
{
    private static readonly DateOnly BillDate = new(2026, 12, 21); // financial year 2026-27

    private readonly HttpClient _http = db.App.CreateClient();
    private readonly DbConnectionFactory _appFactory = new(db.AppClientTemplate);
    private TestClient Client => db.ClientA;
    private string _token = "", _invoicePrefix = "";
    private long _branch, _category, _purity, _stoneType, _rate, _taxRule, _party;

    /// <summary>The last number <see cref="PostAsync"/> took, also when the post then failed at COMMIT.</summary>
    private string? _numberTaken;

    public async Task InitializeAsync()
    {
        _token = (await _http.LoginAsAsync(Client, RoleLogins.Owner)).AccessToken;
        _invoicePrefix = InvoiceTestBase.NewPrefix();
        var code = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await using var conn = db.OpenClient(Client);
        _branch = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.branches (code, name, legal_name, address, gstin, state_code, invoice_prefix)
            VALUES (@C, @C, 'Test Jewellers', '1 Test Bazaar', @G, '24', @P) RETURNING id
            """, new { C = $"IB{code}", P = _invoicePrefix, G = PostgresFixture.FakeGstin("24") });
        _category = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO inventory.item_category (code, name, metal_type, tag_prefix) VALUES (@C, 'Test ring', 'GOLD', @P) RETURNING id
            """, new { C = $"IC{code}", P = Letters(6) });
        _purity = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.metal_purities (code, name, metal_type, touch_percent) VALUES (@C, 'Test 22K', 'GOLD', 91.6) RETURNING id
            """, new { C = $"IP{code}" });
        _stoneType = await conn.ExecuteScalarAsync<long>(
            "INSERT INTO inventory.stone_type (code, name, default_unit) VALUES (@C, 'Test pearl', 'G') RETURNING id", new { C = $"IS{code}" });
        _rate = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO core.daily_rates (purity_id, sell_rate_per_gram, buy_rate_per_gram) VALUES (@P, 6000, 5900) RETURNING id
            """, new { P = _purity });
        _taxRule = await conn.ExecuteScalarAsync<long>("SELECT id FROM core.tax_rules WHERE code = 'GST_3_JEWELLERY'");
        _party = await conn.ExecuteScalarAsync<long>(
            "INSERT INTO core.parties (party_code, name, is_customer, credit_limit_inr) VALUES (@C, 'Test customer', TRUE, 500) RETURNING id", new { C = $"IU{code}" });
    }

    public async Task DisposeAsync() => await _appFactory.DisposeAsync();

    // ---- posting ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_post_in_the_right_order_takes_a_number_and_sells_the_tag()
    {
        var tag = await NewTagAsync();
        var (id, number) = await PostAsync(new Bill { Tag = tag });

        Assert.Equal($"{_invoicePrefix}/2627/000001", number);
        await using var conn = db.OpenAppClient(Client);
        Assert.Equal("caratflow_app", await conn.ExecuteScalarAsync<string>("SELECT current_user"));
        Assert.Equal(("POSTED", number), await conn.QuerySingleAsync<(string, string)>(
            "SELECT status, invoice_no FROM sales.invoice WHERE id = @id", new { id }));
        Assert.Equal(TagStatus.Sold, await TagStatusAsync(tag.Id));
        Assert.Equal((DocumentTypes.SalesInvoice, id), await conn.QuerySingleAsync<(string, long)>(
            "SELECT ref_doc_type, ref_doc_id FROM inventory.stock_movement WHERE tag_id = @Id AND movement_type = 'SALE'", new { tag.Id }));
    }

    [Fact]
    public async Task A_post_that_fails_at_commit_does_not_use_up_its_number()
    {
        var tag = await NewTagAsync();
        await AssertRefusedAsync(() => PostAsync(new Bill { Tag = tag, HeaderOff = "taxable_total" }),
            PostgresErrorMap.InvoiceTotalsMismatch, MessageCodes.InvoiceTotalsMismatch, 422);
        Assert.Equal($"{_invoicePrefix}/2627/000001", _numberTaken); // it had taken the number before COMMIT failed

        // The claim rolled back too: the same tag, at the same row_version, can be sold by the next bill.
        var (_, number) = await PostAsync(new Bill { Tag = tag });
        Assert.Equal($"{_invoicePrefix}/2627/000001", number);
        var (_, next) = await PostAsync(new Bill { Tag = await NewTagAsync() });
        Assert.Equal($"{_invoicePrefix}/2627/000002", next);
    }

    // ---- the check at COMMIT ------------------------------------------------------------------------------

    [Theory]
    [InlineData("taxable_total")]
    [InlineData("old_gold_total")]
    [InlineData("paid_total")]
    public async Task A_header_total_off_by_one_paisa_is_refused(string column) =>
        await AssertRefusedAsync(async () => await PostAsync(new Bill { Tag = await NewTagAsync(), HeaderOff = column }),
            PostgresErrorMap.InvoiceTotalsMismatch, MessageCodes.InvoiceTotalsMismatch, 422);

    [Fact]
    public async Task A_bill_without_lines_is_refused() =>
        await AssertRefusedAsync(async () => await PostAsync(new Bill { Tag = await NewTagAsync(), WithLine = false, Claim = false }),
            PostgresErrorMap.InvoiceIncomplete, MessageCodes.InvoiceIncomplete, 422);

    [Fact]
    public async Task An_unpaid_balance_needs_a_party()
    {
        var tag = await NewTagAsync();
        await AssertRefusedAsync(() => PostAsync(new Bill { Tag = tag, Unpaid = 100m }),
            PostgresErrorMap.InvoiceIncomplete, MessageCodes.InvoiceIncomplete, 422);

        // Migration 124 (D24): and its row on the customer's account, of exactly this amount, asked for by the counter.
        foreach (var wrong in new[]
                 {
                     new Bill { Tag = tag, Unpaid = 100m, PartyId = _party },
                     new Bill { Tag = tag, Unpaid = 100m, PartyId = _party, Udhaar = true, OnAccount = 99m },
                     new Bill { Tag = tag, Unpaid = 100m, PartyId = _party, Udhaar = false, OnAccount = 100m },
                     new Bill { Tag = tag, Unpaid = 0m, PartyId = _party, Udhaar = true, OnAccount = 100m }, // paid, and still a debt
                 })
            await AssertRefusedAsync(() => PostAsync(wrong), PostgresErrorMap.InvoiceIncomplete, MessageCodes.InvoiceIncomplete, 422);

        await PostAsync(new Bill { Tag = tag, Unpaid = 100m, PartyId = _party, Udhaar = true, OnAccount = 100m });
    }

    [Fact]
    public async Task A_line_whose_tag_was_not_claimed_is_refused() =>
        await AssertRefusedAsync(async () => await PostAsync(new Bill { Tag = await NewTagAsync(), Claim = false }),
            PostgresErrorMap.InvoiceTagNotClaimed, MessageCodes.InvoiceTagNotClaimed, 409);

    /// <summary>The claim would already stop bill 2 in C#. Skipping it proves the database also refuses it by itself.</summary>
    [Fact]
    public async Task A_tag_sold_on_one_bill_cannot_be_posted_on_a_second()
    {
        var tag = await NewTagAsync();
        await PostAsync(new Bill { Tag = tag });
        await AssertRefusedAsync(() => PostAsync(new Bill { Tag = tag, Claim = false }),
            PostgresErrorMap.InvoiceTagNotClaimed, MessageCodes.InvoiceTagNotClaimed, 409);
    }

    [Theory]
    [InlineData(2025, "2526", "ck_invoice_fiscal_year")] // the number agrees with fiscal_year, but not with the date
    [InlineData(2026, "2526", "ck_invoice_no_year")]     // fiscal_year is right, the number's year is not
    public async Task An_invoice_number_of_another_year_is_refused(int fiscalYear, string yearInNumber, string constraint)
    {
        var tag = await NewTagAsync();
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            PostAsync(new Bill { Tag = tag, FiscalYear = fiscalYear, YearInNumber = yearInNumber }));
        Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (ex.SqlState, ex.ConstraintName));
    }

    // ---- posted bills are append-only (D6) ----------------------------------------------------------------

    [Fact]
    public async Task A_line_cannot_be_added_to_a_posted_bill()
    {
        var (id, _) = await PostAsync(new Bill { Tag = await NewTagAsync() });
        var extra = await NewTagAsync();
        await using var scope = await ClientDb().BeginWriteAsync();
        await AssertRefusedAsync(() => InsertLineAsync(scope, id, 2, extra, Amounts.For(extra)),
            PostgresErrorMap.DocumentPosted, MessageCodes.DocumentPosted, 409);
    }

    /// <summary>
    /// Migration 116: sales.invoice's guard lets OWNER, ADMIN, MANAGER and CASHIER void (every other document stays
    /// owner-only, PostedDocumentTests). An auditor never may; a cashier's bare SQL void, without its refunds and pieces,
    /// fails at COMMIT.
    /// </summary>
    [Fact]
    public async Task An_auditor_cannot_void_a_posted_bill_and_a_bare_void_fails_at_commit()
    {
        var (id, _) = await PostAsync(new Bill { Tag = await NewTagAsync() });
        const string Void = "UPDATE sales.invoice SET status = 'VOID', void_reason = 'test' WHERE id = @id";
        await using (var scope = await ClientDb(userId: $"{Client.Code.ToLowerInvariant()}-{RoleLogins.Auditor}").BeginWriteAsync())
        {
            await AssertRefusedAsync(() => scope.Connection.ExecuteAsync(Void, new { id }, scope.Transaction),
                PostgresErrorMap.VoidRoleNotAllowed, MessageCodes.VoidRoleNotAllowed, 403);
        }
        await using (var scope = await ClientDb(userId: Client.UserId).BeginWriteAsync())
        {
            await scope.Connection.ExecuteAsync(Void, new { id }, scope.Transaction);
            await AssertRefusedAsync(() => scope.Transaction.CommitAsync(),
                PostgresErrorMap.InvoiceVoidIncomplete, MessageCodes.InvoiceVoidIncomplete, 422);
        }
    }

    /// <summary>
    /// TRAP: a [Scoped] DocumentRepository for invoices would switch this endpoint on. It would void the bill without its
    /// refunds and leave its tags SOLD. Bills are voided only by POST api/sales/invoices/{id}/void (InvoiceVoidService,
    /// migration 116); this generic endpoint must keep answering 404 for them.
    /// </summary>
    [Fact]
    public async Task The_void_endpoint_does_not_void_a_sales_invoice()
    {
        var tag = await NewTagAsync();
        var (id, number) = await PostAsync(new Bill { Tag = tag });
        await using var conn = db.OpenAppClient(Client);
        var version = await conn.ExecuteScalarAsync<int>("SELECT row_version FROM sales.invoice WHERE id = @id", new { id });

        // Everything else is right: the owner, a reason, the current version.
        var response = await _http.SendJsonAsync($"/api/documents/{DocumentTypes.SalesInvoice}/{id}/void", new { reason = "test", rowVersion = version }, _token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(("POSTED", number, version), await conn.QuerySingleAsync<(string, string, int)>(
            "SELECT status, invoice_no, row_version FROM sales.invoice WHERE id = @id", new { id }));
        Assert.Equal(TagStatus.Sold, await TagStatusAsync(tag.Id));
        using var scope = db.App.Services.CreateScope();
        Assert.DoesNotContain(scope.ServiceProvider.GetServices<IVoidableDocument>(), d => d.DocType == DocumentTypes.SalesInvoice);
    }

    [Fact]
    public async Task A_posted_bill_can_be_opened_but_not_saved_or_deleted_as_a_draft()
    {
        var (id, number) = await PostAsync(new Bill { Tag = await NewTagAsync() });
        var login = await _http.PostLoginAsync(Client.Code, RoleLogins.Owner, Client.Password, _branch);
        var token = (await login.ReadAsync<Core.Auth.LoginResponse>()).Data!.AccessToken;
        await using var conn = db.OpenAppClient(Client);
        var version = await conn.ExecuteScalarAsync<int>("SELECT row_version FROM sales.invoice WHERE id = @id", new { id });
        var other = await NewTagAsync();

        var opened = await _http.SendJsonAsync($"/api/sales/invoices/{id}", null, token, HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.Contains(number, await opened.Content.ReadAsStringAsync());

        var save = await _http.SendJsonAsync("/api/sales/invoices/save",
            new { id, rowVersion = version, lines = new[] { new { tagId = other.Id, tagRowVersion = other.RowVersion } } }, token);
        var delete = await _http.SendJsonAsync($"/api/sales/invoices/{id}?rowVersion={version}", null, token, HttpMethod.Delete);
        foreach (var refused in new[] { save, delete })
        {
            Assert.Equal((HttpStatusCode.Conflict, MessageCodes.DocumentPosted), (refused.StatusCode, (await refused.ReadAsync<object>()).Messages[0].Code));
        }
    }

    // ---- the claim's row_version check --------------------------------------------------------------------

    [Fact]
    public async Task A_tag_edited_after_the_scan_must_be_scanned_again()
    {
        var scanned = await SaveTagAsync(TagHeader());
        var edited = await SaveTagAsync(TagHeader(scanned, makingValue: 500m)); // same weights: only the claim sees it

        await AssertChangedSinceScanAsync(scanned);
        Assert.Equal(TagStatus.InStock, await TagStatusAsync(scanned.Id));
        await using var scope = await ClientDb(Client.HomeBranchId).BeginWriteAsync();
        var claimed = await ClaimAsync(scope, Client.HomeBranchId, 1, new TagClaim(edited.Id, edited.RowVersion));
        Assert.Equal(500m, Assert.Single(claimed).MakingValue);
    }

    /// <summary>
    /// TagService.SaveAsync always updates the tag header. If a later change skips an "unchanged" header, a stone
    /// rate edit no longer moves row_version and the claim would sell at the old price. This test stops that.
    /// </summary>
    [Fact]
    public async Task A_stone_rate_edit_moves_the_tag_row_version()
    {
        var scanned = await SaveTagAsync(TagHeader(), new
        {
            add = new[] { new { stoneTypeId = _stoneType, pieces = 1, weight = 0.5m, weightUnit = "G", rate = 100m } },
            update = Array.Empty<object>(), delete = Array.Empty<object>(),
        });
        var stone = Assert.Single(scanned.Stones);

        var edited = await SaveTagAsync(TagHeader(scanned), new
        {
            add = Array.Empty<object>(),
            update = new[] { new { id = stone.Id, rowVersion = stone.RowVersion, stoneTypeId = _stoneType, pieces = 1, weight = 0.5m, weightUnit = "G", rate = 200m } },
            delete = Array.Empty<object>(),
        });

        Assert.Equal((50m, 100m), (stone.Amount, Assert.Single(edited.Stones).Amount));
        Assert.Equal((scanned.GrossWt, scanned.NetWt, scanned.MakingValue), (edited.GrossWt, edited.NetWt, edited.MakingValue));
        Assert.True(edited.RowVersion > scanned.RowVersion);
        await AssertChangedSinceScanAsync(scanned);
    }

    [Fact]
    public async Task Another_branchs_tag_is_not_available_and_its_number_is_not_shown()
    {
        var tag = await SaveTagAsync(TagHeader()); // in the home branch
        await using var scope = await ClientDb().BeginWriteAsync();
        var ex = await Assert.ThrowsAsync<AppException>(() => ClaimAsync(scope, _branch, 1, new TagClaim(tag.Id, tag.RowVersion)));
        Assert.Equal((MessageCodes.TagNotAvailable, tag.Id.ToString()), (ex.Errors[0].MessageCode, ex.Errors[0].Parameters!["tagNo"]));
    }

    [Fact]
    public async Task The_same_tag_twice_in_one_claim_is_refused()
    {
        var tag = await NewTagAsync();
        await using var scope = await ClientDb().BeginWriteAsync();
        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ClaimAsync(scope, _branch, 1, new TagClaim(tag.Id, tag.RowVersion), new TagClaim(tag.Id, tag.RowVersion + 1)));
        Assert.Equal((MessageCodes.ValidationError, 422), (ex.Errors[0].MessageCode, ex.StatusCode));
    }

    /// <summary>
    /// Deterministic: B's claim is proven to be waiting for A's row lock (pg_stat_activity) before A commits,
    /// so the test always goes through the wait-then-re-check path, never through lucky timing.
    /// </summary>
    [Fact]
    public async Task Of_two_concurrent_claims_of_one_tag_exactly_one_wins()
    {
        var tag = await NewTagAsync();
        var claim = new TagClaim(tag.Id, tag.RowVersion);
        await using var a = await ClientDb().BeginWriteAsync();
        await using var b = await ClientDb().BeginWriteAsync();

        await ClaimAsync(a, _branch, 1, claim); // A holds the row lock
        var second = ClaimAsync(b, _branch, 2, claim);
        await WaitUntilBlockedAsync(b.Connection.ProcessID, second);
        await a.CommitAsync();

        var ex = await Assert.ThrowsAsync<AppException>(() => second);
        Assert.Equal((MessageCodes.TagNotAvailable, 409, tag.TagNo),
            (ex.Errors[0].MessageCode, ex.StatusCode, (string)ex.Errors[0].Parameters!["tagNo"]!));
        await using var conn = db.OpenAppClient(Client);
        Assert.Equal(1L, await conn.QuerySingleAsync<long>( // one SALE movement, and it is A's
            "SELECT ref_doc_id FROM inventory.stock_movement WHERE tag_id = @Id AND movement_type = 'SALE'", new { tag.Id }));
    }

    // ---- helpers: tags and claims -------------------------------------------------------------------------

    private static string Letters(int count) =>
        new(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))).ToArray());

    private ClientDb ClientDb(long? branch = null, string userId = "owner") =>
        new(new FakeClientContext(Client, userId, branch ?? _branch), _appFactory);

    private TagStockService StockService(long branch) =>
        new(new TransactionRunner(ClientDb(branch)), new FakeClientContext(Client, "owner", branch));

    private Task<IReadOnlyList<ClaimedTag>> ClaimAsync(ClientWriteScope scope, long branch, long invoiceId, params TagClaim[] tags) =>
        StockService(branch).ClaimAsync(tags, DocumentTypes.SalesInvoice, invoiceId, scope);

    private object TagHeader(TagDto? edit = null, decimal makingValue = 450.5m) => new
    {
        id = edit?.Id, rowVersion = edit?.RowVersion, categoryId = _category, purityId = _purity, grossWt = 10m,
        makingType = "PER_GRAM", makingValue,
    };

    /// <summary>Saves through the real tag API, in the home branch.</summary>
    private async Task<TagDto> SaveTagAsync(object header, object? stones = null)
    {
        var response = await _http.SendJsonAsync("/api/stock/tags/save", new { header, stones }, _token);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.ReadAsync<TagSaveResponse>()).Data!.Tag;
    }

    /// <summary>A new 10 g tag, moved to this test's branch, at the version a counter there would scan.</summary>
    private async Task<TagDto> NewTagAsync()
    {
        var tag = await SaveTagAsync(TagHeader());
        var moved = await StockService(Client.HomeBranchId).TransferAsync(tag.Id, new TagTransferRequest(tag.RowVersion, _branch), default);
        return tag with { BranchId = _branch, RowVersion = moved.RowVersion };
    }

    private async Task<string?> TagStatusAsync(long id)
    {
        await using var conn = db.OpenAppClient(Client);
        return await conn.ExecuteScalarAsync<string>("SELECT status FROM inventory.tag WHERE id = @id", new { id });
    }

    private async Task AssertChangedSinceScanAsync(TagDto scanned)
    {
        await using var scope = await ClientDb(Client.HomeBranchId).BeginWriteAsync();
        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ClaimAsync(scope, Client.HomeBranchId, 1, new TagClaim(scanned.Id, scanned.RowVersion)));
        Assert.Equal((MessageCodes.TagChangedSinceScan, 409, scanned.TagNo),
            (ex.Errors[0].MessageCode, ex.StatusCode, (string)ex.Errors[0].Parameters!["tagNo"]!));
    }

    /// <summary>Polls until backend <paramref name="pid"/> waits on a lock. Fails if its work ends first, or after 30 s.</summary>
    private async Task WaitUntilBlockedAsync(int pid, Task work)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var conn = db.OpenClient(Client);
        while (!await conn.ExecuteScalarAsync<bool>(
                   "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE pid = @pid AND wait_event_type = 'Lock')", new { pid }))
        {
            Assert.False(work.IsCompleted, "The second claim finished without waiting for the first one's lock.");
            timeout.Token.ThrowIfCancellationRequested();
        }
    }

    /// <summary>The database refuses with <paramref name="sqlState"/>, and the API answers with this code and status.</summary>
    private static async Task AssertRefusedAsync(Func<Task> action, string sqlState, string messageCode, int httpStatus)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal(sqlState, ex.SqlState);
        var mapped = PostgresErrorMap.ToAppException(ex);
        Assert.NotNull(mapped);
        Assert.Equal((messageCode, httpStatus), (mapped.Errors[0].MessageCode, mapped.StatusCode));
    }

    // ---- helpers: a bill ----------------------------------------------------------------------------------

    /// <summary>A bill with one tag, old gold and two payments. The defaults post; each test breaks one thing.</summary>
    private sealed record Bill
    {
        public required TagDto Tag { get; init; }
        public bool WithLine { get; init; } = true;
        public bool Claim { get; init; } = true;
        /// <summary>The header total to store 0.01 too high.</summary>
        public string? HeaderOff { get; init; }
        public decimal Unpaid { get; init; }
        public long? PartyId { get; init; }
        public int FiscalYear { get; init; } = 2026;
        public string YearInNumber { get; init; } = "2627";
        public bool Udhaar { get; init; }
        public decimal? OnAccount { get; init; }
    }

    /// <summary>Just enough maths for a valid line. NOT the bill rules: those belong to BillCalculator (B1).</summary>
    private sealed record Amounts(decimal Metal, decimal Making, decimal Taxable, decimal Gst)
    {
        public decimal Total => Taxable + Gst + Gst; // CGST + SGST, 1.5% each

        public static Amounts For(TagDto tag)
        {
            var metal = Round(tag.NetWt * 6000m);
            var making = Round(tag.NetWt * tag.MakingValue);
            return new Amounts(metal, making, metal + making, Round((metal + making) * 1.5m / 100));
        }

        private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// TEST ONLY. Posts a bill with raw SQL, so a test can break ONE thing the real service (InvoicePostService, tested in
    /// InvoicePostTests) never gets wrong. It proves the database checks by themselves; nothing in the API may copy it.
    /// </summary>
    private async Task<(long Id, string Number)> PostAsync(Bill bill)
    {
        const decimal oldGold = 7965.00m; // 1.5 g net at 90% = 1.350 g fine, at 5900
        const decimal upi = 50000m;
        var line = Amounts.For(bill.Tag);
        var beforeRounding = line.Total - oldGold;
        var net = Math.Round(beforeRounding, 0, MidpointRounding.AwayFromZero);
        var paid = net - bill.Unpaid;
        decimal Off(string column) => bill.HeaderOff == column ? 0.01m : 0m;

        await using var scope = await ClientDb().BeginWriteAsync();
        var (conn, tx) = (scope.Connection, scope.Transaction);

        // 1. The header as DRAFT, then everything under it: the D6 guard refuses lines under a POSTED header.
        var id = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO sales.invoice (branch_id, invoice_date, party_id, cust_state_code, is_inter_state, tax_rule_version,
                                       taxable_total, cgst_total, sgst_total, invoice_total, old_gold_total, round_off, net_payable, paid_total, rest_on_udhaar)
            VALUES (@Branch, @BillDate, @PartyId, '24', FALSE, 'test', @Taxable, @Gst, @Gst, @Total, @OldGold, @RoundOff, @Net, @Paid, @Udhaar)
            RETURNING id
            """, new
        {
            Branch = _branch, BillDate, bill.PartyId, bill.Udhaar, line.Gst, Net = net, RoundOff = net - beforeRounding,
            Taxable = line.Taxable + Off("taxable_total"), Total = line.Total + Off("taxable_total"), // ck_invoice_total ties the two
            OldGold = oldGold + Off("old_gold_total"), Paid = paid + Off("paid_total"),
        }, tx);
        if (bill.WithLine) await InsertLineAsync(scope, id, 1, bill.Tag, line);
        await conn.ExecuteAsync("""
            INSERT INTO sales.invoice_old_gold (invoice_id, line_no, description, metal_type, gross_wt, less_wt, net_wt, touch_percent, fine_wt, rate_per_gram, amount)
            VALUES (@id, 1, 'Old chain', 'GOLD', 2, 0.5, 1.5, 90, 1.350, 5900, @oldGold);
            INSERT INTO sales.invoice_payment (invoice_id, line_no, mode, amount, reference)
            VALUES (@id, 1, 'UPI', @upi, 'UPI-REF'), (@id, 2, 'CASH', @cash, NULL);
            """, new { id, oldGold, upi, cash = paid - upi }, tx);

        // 2. Claim the tag at the version the counter priced from.
        if (bill.Claim) await ClaimAsync(scope, _branch, id, new TagClaim(bill.Tag.Id, bill.Tag.RowVersion));

        // 3. The number, inside this transaction: a rollback gives it back.
        var fiscalYear = (short)bill.FiscalYear;
        var no = await conn.ExecuteScalarAsync<int>("""
            INSERT INTO sales.invoice_number_series AS s (branch_id, fiscal_year, last_no) VALUES (@Branch, @fiscalYear, 1)
            ON CONFLICT (branch_id, fiscal_year) DO UPDATE SET last_no = s.last_no + 1
            RETURNING last_no
            """, new { Branch = _branch, fiscalYear }, tx);
        var number = _numberTaken = $"{_invoicePrefix}/{bill.YearInNumber}/{no:D6}";

        if (bill.OnAccount is { } owed)
        {
            await conn.ExecuteAsync("""
                INSERT INTO ledger.account_entry (party_id, branch_id, business_day, kind, amount, invoice_id)
                VALUES (@PartyId, @Branch, @BillDate, 'BILL', @owed, @id)
                """, new { bill.PartyId, Branch = _branch, BillDate, owed, id }, tx);
        }

        // 4. The status LAST. The deferred check then runs at COMMIT.
        await conn.ExecuteAsync("UPDATE sales.invoice SET status = 'POSTED', invoice_no = @number, fiscal_year = @fiscalYear WHERE id = @id",
            new { id, number, fiscalYear }, tx);
        await scope.CommitAsync();
        return (id, number);
    }

    private Task InsertLineAsync(ClientWriteScope scope, long invoiceId, int lineNo, TagDto tag, Amounts a) =>
        scope.Connection.ExecuteAsync("""
            INSERT INTO sales.invoice_line (invoice_id, line_no, tag_id, tag_row_version, purity_id, touch_percent, hsn_code,
                gross_wt, stone_wt, net_wt, fine_wt, daily_rate_id, rate_per_gram, metal_value, making_type, making_value, making_amount,
                taxable_value, tax_rule_id, cgst_percent, sgst_percent, cgst_amount, sgst_amount, line_total)
            VALUES (@invoiceId, @lineNo, @Id, @RowVersion, @PurityId, @TouchPercent, '7113',
                @GrossWt, @StoneWt, @NetWt, @FineWt, @Rate, 6000, @Metal, @MakingType, @MakingValue, @Making,
                @Taxable, @TaxRule, 1.5, 1.5, @Gst, @Gst, @Total)
            """, new
        {
            invoiceId, lineNo, tag.Id, tag.RowVersion, tag.PurityId, tag.TouchPercent, tag.GrossWt, tag.StoneWt, tag.NetWt, tag.FineWt,
            Rate = _rate, a.Metal, tag.MakingType, tag.MakingValue, a.Making, a.Taxable, TaxRule = _taxRule, a.Gst, a.Total,
        }, scope.Transaction);
}
