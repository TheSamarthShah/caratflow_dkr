using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>Migration 113: the seller and line-name snapshot, the shop-details check, and who posted a bill (D18 "Seller snapshot").</summary>
public sealed partial class InvoicePostTests
{
    /// <summary>
    /// The D6 guard and the change history were attached before 113 existed. Both must cover its columns by themselves:
    /// the guard compares the whole row (to_jsonb), the history records every column that is not skipped.
    /// </summary>
    [Fact]
    public async Task The_posted_guard_and_the_history_cover_the_new_columns()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        await using var conn = Db.OpenClient(Client);
        var id = Id(draft);

        // History: a raw update of a DRAFT's new columns is recorded, value by value.
        await conn.ExecuteAsync("UPDATE sales.invoice SET seller_legal_name = 'Raw SQL Jewellers' WHERE id = @id", new { id });
        await conn.ExecuteAsync("UPDATE sales.invoice_line SET item_name = 'Raw ring' WHERE invoice_id = @id", new { id });
        Assert.Equal("Raw SQL Jewellers", await conn.ExecuteScalarAsync<string>("""
            SELECT changes -> 'seller_legal_name' ->> 'new' FROM audit.row_change
            WHERE table_name = 'sales.invoice' AND row_key = @Key ORDER BY id DESC LIMIT 1
            """, new { Key = id.ToString(CultureInfo.InvariantCulture) }));
        Assert.Equal("Raw ring", await conn.ExecuteScalarAsync<string>("""
            SELECT changes -> 'item_name' ->> 'new' FROM audit.row_change
            WHERE table_name = 'sales.invoice_line' AND changes ? 'item_name' ORDER BY id DESC LIMIT 1
            """));

        // Guard: once posted, none of the new columns can change, not even through raw SQL as the owner.
        await PostOkAsync(await GetAsync(id));
        Assert.Equal("POSTED", await conn.ExecuteScalarAsync<string>("""
            SELECT changes -> 'status' ->> 'new' FROM audit.row_change
            WHERE table_name = 'sales.invoice' AND row_key = @Key AND changes ? 'posted_by' ORDER BY id DESC LIMIT 1
            """, new { Key = id.ToString(CultureInfo.InvariantCulture) }));
        foreach (var sql in new[]
        {
            "UPDATE sales.invoice SET seller_gstin = '27AAAAA0000A1Z5' WHERE id = @id",
            "UPDATE sales.invoice SET seller_name = 'Renamed' WHERE id = @id",
            "UPDATE sales.invoice SET posted_by = @other WHERE id = @id",
            "UPDATE sales.invoice SET posted_at = '2020-01-01' WHERE id = @id",
            "UPDATE sales.invoice_line SET purity_name = 'Other' WHERE invoice_id = @id",
            "UPDATE sales.invoice_line SET huids = 'ZZZ999' WHERE invoice_id = @id",
        })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql, new { id, other = Client.SecondUserId }));
            Assert.Equal("CFP01", ex.SqlState);
        }
    }

    // ---- what the bill keeps ---------------------------------------------------------------------------------------

    [Fact]
    public async Task A_posted_bill_keeps_the_shop_category_purity_and_huids_it_was_posted_with()
    {
        var tag = await NewTagAsync(2m);
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("INSERT INTO inventory.tag_huid (tag_id, huid) VALUES (@tag, 'AB12CD'), (@tag, 'EF34GH')", new { tag });
        await conn.ExecuteAsync("UPDATE core.branches SET phone = '07912345678', bis_license_no = 'HM/C-1234567' WHERE id = @_branch", new { _branch });
        var id = Id((await PostOkAsync(await PaidDraftAsync(tag)))["bill"]!);

        // Everything renamed after the post.
        await conn.ExecuteAsync("""
            UPDATE core.branches SET name = 'New name', legal_name = 'New Legal Pvt Ltd', address = '9 New Road', city = 'Surat',
                   pincode = '395001', phone = '02612345678', bis_license_no = 'HM/C-7654321' WHERE id = @_branch;
            UPDATE inventory.item_category SET name = 'Renamed ring' WHERE id = @_category;
            UPDATE core.metal_purities SET name = 'Renamed gold' WHERE id = @_purity;
            """, new { _branch, _category, _purity });

        var bill = await GetAsync(id);
        var seller = bill["seller"]!;
        Assert.Equal(($"DB{_suffix}", $"DB{_suffix} Jewellers Pvt Ltd", "1 Test Bazaar\nAhmedabad - 380001", "07912345678", "24", "24AAAAA0000A1Z5", "HM/C-1234567"),
            ((string)seller["name"]!, (string)seller["legalName"]!, (string)seller["address"]!, (string)seller["phone"]!,
             (string)seller["stateCode"]!, (string)seller["gstin"]!, (string)seller["bisNo"]!));
        var line = bill["lines"]![0]!;
        Assert.Equal(("Draft ring", "Draft gold", "AB12CD, EF34GH"), ((string)line["itemName"]!, (string)line["purityName"]!, (string)line["huids"]!));
    }

    [Fact]
    public async Task A_draft_stores_no_seller_and_shows_todays_names()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        Assert.Null(draft["seller"]);
        await using var conn = Db.OpenClient(Client);
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM sales.invoice i JOIN sales.invoice_line l ON l.invoice_id = i.id
            WHERE i.id = @Id AND (num_nonnulls(i.seller_name, i.seller_legal_name, i.seller_address, i.seller_phone, i.seller_state_code,
                  i.seller_gstin, i.seller_bis_no, i.posted_at, i.posted_by, l.item_name, l.purity_name, l.huids) > 0)
            """, new { Id = Id(draft) }));

        await conn.ExecuteAsync("UPDATE inventory.item_category SET name = 'Renamed ring' WHERE id = @_category", new { _category });
        Assert.Equal("Renamed ring", (string)(await GetAsync(Id(draft)))["lines"]![0]!["itemName"]!);
    }

    [Fact]
    public async Task A_new_shop_name_between_save_and_post_is_not_a_price_change()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        await using (var conn = Db.OpenClient(Client))
        {
            await conn.ExecuteAsync("UPDATE core.branches SET legal_name = 'Renamed Jewellers LLP' WHERE id = @_branch", new { _branch });
            await conn.ExecuteAsync("UPDATE inventory.item_category SET name = 'Renamed ring' WHERE id = @_category", new { _category });
        }
        var bill = (await PostOkAsync(draft))["bill"]!;
        Assert.Equal("Renamed Jewellers LLP", (string)bill["seller"]!["legalName"]!);
        Assert.Equal("Renamed ring", (string)bill["lines"]![0]!["itemName"]!);
    }

    [Fact]
    public async Task The_bill_records_who_posted_it_and_when()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var bill = (await PostOkAsync(await PaidDraftAsync(await NewTagAsync(2m))))["bill"]!;
        var postedAt = DateTimeOffset.Parse((string)bill["postedAt"]!, CultureInfo.InvariantCulture);

        Assert.Equal(Client.UserId, (string)bill["postedBy"]!);
        Assert.InRange(postedAt, before, DateTimeOffset.UtcNow.AddSeconds(1));
        // invoice_date and posted_at come from the same instant.
        Assert.Equal((string)bill["invoiceDate"]!, postedAt.ToOffset(TimeSpan.FromMinutes(330)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    // ---- the shop's details must be complete ---------------------------------------------------------------------------

    [Theory]
    [InlineData("legal_name", "Legal name")]
    [InlineData("address", "Address")]
    [InlineData("gstin", "GSTIN")]
    [InlineData("invoice_prefix", "Invoice prefix")]
    public async Task Each_missing_shop_detail_refuses_the_post_takes_no_number_and_claims_no_tag(string column, string caption)
    {
        var tag = await NewTagAsync(2m);
        var draft = await PaidDraftAsync(tag);
        await SetBranchAsync($"{column} = NULL");

        var message = await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.UnprocessableEntity, MessageCodes.ShopDetailsMissing);
        Assert.Contains($": {caption} missing", message.Text);
        Assert.Contains("Branches", message.Text); // tells the cashier where it is fixed
        Assert.Equal(("IN_STOCK", 1), await TagAsync(tag));
        Assert.Null(await LastNumberAsync());
        await AssertUnchangedAsync(draft);

        // The cashier already learns it on the first scan.
        var calculated = await OkAsync("calculate", Bill(await NewTagAsync(2m)));
        Assert.Equal([(MessageCodes.ShopDetailsMissing, null, "WARNING")], Warnings(calculated));
    }

    [Fact]
    public async Task Everything_missing_is_one_message_naming_it_all()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        await SetBranchAsync("legal_name = NULL, address = '  ', gstin = NULL, invoice_prefix = NULL");
        var message = await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.UnprocessableEntity, MessageCodes.ShopDetailsMissing);
        Assert.Contains("Legal name, Address, GSTIN, Invoice prefix missing", message.Text);
        Assert.Single(Warnings(await OkAsync("save", Bill(await NewTagAsync(2m)))));
    }

    [Fact]
    public async Task A_gstin_of_another_state_refuses_the_post_and_warns_before()
    {
        var tag = await NewTagAsync(2m);
        var draft = await PaidDraftAsync(tag);
        await SetBranchAsync("gstin = '27AAAAA0000A1Z5'");

        var message = await AssertRefusedAsync(await PostAsync(draft), HttpStatusCode.UnprocessableEntity, MessageCodes.GstinStateMismatch);
        Assert.Contains("27", message.Text);
        Assert.Equal(("IN_STOCK", 1), await TagAsync(tag));
        Assert.Equal([(MessageCodes.GstinStateMismatch, null, "WARNING")], Warnings(await OkAsync("calculate", Bill(await NewTagAsync(2m)))));
    }

    // ---- a branch edit and a post at the same time ----------------------------------------------------------------------

    /// <summary>The edit holds the branch row first: the post waits at step 2, then reads the committed edit, all of it.</summary>
    [Fact]
    public async Task A_post_waiting_for_a_branch_edit_gets_all_the_new_details()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        HttpResponseMessage? posted = null;
        await RunWhileHoldingAsync(
            "UPDATE core.branches SET legal_name = 'Edited Legal LLP', address = '7 Edited Road', city = 'Vadodara', pincode = '390001' WHERE id = @id",
            _branch, commit: true, async () => posted = await PostAsync(draft));

        var seller = (await DataAsync(posted!))["bill"]!["seller"]!;
        Assert.Equal(("Edited Legal LLP", "7 Edited Road\nVadodara - 390001"), ((string)seller["legalName"]!, (string)seller["address"]!));
    }

    /// <summary>
    /// The post holds the branch FOR SHARE and waits for the number series (held here); the branch save through the API
    /// then waits for the post. The bill gets all the old details, and the save goes through after the post.
    /// </summary>
    [Fact]
    public async Task A_branch_edit_waiting_for_a_post_leaves_the_bill_with_all_the_old_details()
    {
        await PostOkAsync(await PaidDraftAsync(await NewTagAsync(2m))); // creates the series row to hold
        var draft = await PaidDraftAsync(await NewTagAsync(2m));
        var admin = await SignInAsync(RoleLogins.Admin, _branch);
        var branch = await DataAsync(await _http.SendJsonAsync($"/api/branches/{_branch}", null, admin, HttpMethod.Get));
        branch["legalName"] = "Edited Legal LLP";
        branch["address"] = "7 Edited Road";

        HttpResponseMessage? posted = null, saved = null;
        await RunWhileLockedAsync("SELECT 1 FROM sales.invoice_number_series WHERE branch_id = @id FOR UPDATE", _branch,
            async () => posted = await PostAsync(draft),
            async () => saved = await _http.SendJsonAsync("/api/branches/save", new { update = new[] { branch } }, admin));

        Assert.Equal(HttpStatusCode.OK, saved!.StatusCode);
        var seller = (await DataAsync(posted!))["bill"]!["seller"]!;
        Assert.Equal(($"DB{_suffix} Jewellers Pvt Ltd", "1 Test Bazaar\nAhmedabad - 380001"), ((string)seller["legalName"]!, (string)seller["address"]!));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    private async Task SetBranchAsync(string set)
    {
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync($"UPDATE core.branches SET {set} WHERE id = @_branch", new { _branch });
    }

    /// <summary>As <see cref="RunWhileLockedAsync"/>, but the held statement is a change that is committed (or rolled back) at the end.</summary>
    private async Task RunWhileHoldingAsync(string sql, long id, bool commit, params Func<Task>[] work)
    {
        await using var blocker = Db.OpenClient(Client);
        await blocker.OpenAsync();
        await using var tx = await blocker.BeginTransactionAsync();
        await blocker.ExecuteAsync(sql, new { id }, tx);

        await using var monitor = Db.OpenClient(Client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var running = new List<Task>();
        foreach (var start in work)
        {
            running.Add(start());
            while (await monitor.ExecuteScalarAsync<int>(
                       "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < running.Count)
            {
                Assert.False(running.Any(r => r.IsCompleted), "The work finished without waiting for the lock.");
                await Task.Delay(10, timeout.Token);
            }
        }
        if (commit) await tx.CommitAsync(); else await tx.RollbackAsync();
        await Task.WhenAll(running);
    }
}
