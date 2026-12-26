using System.Net;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Migration 115: printing a POSTED bill (D18 "Printing"). Every call runs the API as caratflow_app, like the whole suite;
/// the owner login only prepares data and reads the copy rows.
/// </summary>
public sealed partial class InvoicePostTests
{
    private Task<HttpResponseMessage> SendPrintAsync(long id, string? token = null) =>
        _http.SendJsonAsync($"{Base}/{id}/print", new { }, token ?? _token);

    private async Task<JsonNode> PrintOkAsync(long id, string? token = null) => await DataAsync(await SendPrintAsync(id, token));

    private async Task<long> PostedIdAsync(params long[] tags) => Id((await PostOkAsync(await PaidDraftAsync(tags)))["bill"]!);

    private async Task<List<(int CopyNo, string PrintedBy)>> CopiesAsync(long id)
    {
        await using var conn = Db.OpenClient(Client);
        return (await conn.QueryAsync<(int, string)>(
            "SELECT copy_no, printed_by FROM sales.invoice_print WHERE invoice_id = @id ORDER BY copy_no", new { id })).AsList();
    }

    [Fact]
    public async Task Printing_counts_copies_and_answers_the_bill_as_stored()
    {
        var id = await PostedIdAsync(await NewTagAsync(2m));

        var first = await PrintOkAsync(id);
        var second = await PrintOkAsync(id);

        Assert.Equal((1, 2), ((int)first["copyNo"]!, (int)second["copyNo"]!));
        Assert.Equal(id, (long)first["bill"]!["id"]!);
        Assert.Equal("POSTED", (string)first["bill"]!["status"]!);
        Assert.Equal([(1, Client.UserId), (2, Client.UserId)], await CopiesAsync(id));
    }

    [Fact]
    public async Task Another_branchs_bill_is_not_found_and_uses_no_copy()
    {
        var id = await PostedIdAsync(await NewTagAsync(2m));
        var other = await SignInAsync(RoleLogins.Owner, Client.HomeBranchId); // even the owner, at another branch

        await AssertRefusedAsync(await SendPrintAsync(id, other), HttpStatusCode.NotFound, MessageCodes.NotFound);
        Assert.Empty(await CopiesAsync(id));
    }

    [Fact]
    public async Task A_draft_is_not_printed()
    {
        var draft = await PaidDraftAsync(await NewTagAsync(2m));

        await AssertRefusedAsync(await SendPrintAsync(Id(draft)), HttpStatusCode.Conflict, MessageCodes.InvoiceNotPosted);
        Assert.Empty(await CopiesAsync(Id(draft)));
    }

    [Fact]
    public async Task A_role_without_sales_bill_may_not_print()
    {
        var id = await PostedIdAsync(await NewTagAsync(2m));
        var auditor = await SignInAsync(RoleLogins.Auditor, _branch); // sales.view: may open the bill, not print it

        var response = await SendPrintAsync(id, auditor);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await CopiesAsync(id));
        await DataAsync(await _http.SendJsonAsync($"{Base}/{id}", null, auditor, HttpMethod.Get)); // the bill itself it may read
    }

    /// <summary>
    /// Two counters print the same bill at once. Both are proven to wait on the bill row (pg_stat_activity) before the
    /// test lets go, so without the FOR UPDATE both would read MAX = 0 and one would fail on the primary key.
    /// </summary>
    [Fact]
    public async Task Two_prints_at_once_get_copies_1_and_2()
    {
        var id = await PostedIdAsync(await NewTagAsync(2m));
        var cashier2 = await SignInAsync(RoleLogins.Manager, _branch);

        var responses = await PostWhileLockedAsync("SELECT 1 FROM sales.invoice WHERE id = @id FOR UPDATE", id,
            () => SendPrintAsync(id), () => SendPrintAsync(id, cashier2));

        var copies = new List<int>();
        foreach (var r in responses) copies.Add((int)(await DataAsync(r))["copyNo"]!);
        Assert.Equal([1, 2], copies.Order());
        Assert.Equal([1, 2], (await CopiesAsync(id)).Select(c => c.CopyNo));
    }

    [Fact]
    public async Task A_renamed_shop_still_prints_the_name_it_posted_with()
    {
        var tag = await NewTagAsync(2m);
        await using var conn = Db.OpenClient(Client);
        await conn.ExecuteAsync("INSERT INTO inventory.tag_huid (tag_id, huid) VALUES (@tag, 'AB12CD'), (@tag, 'EF34GH')", new { tag });
        var id = await PostedIdAsync(tag);
        await conn.ExecuteAsync("""
            UPDATE core.branches SET name = 'New name', legal_name = 'New Legal Pvt Ltd', address = '9 New Road' WHERE id = @_branch;
            UPDATE inventory.item_category SET name = 'Renamed ring' WHERE id = @_category;
            """, new { _branch, _category });

        var bill = (await PrintOkAsync(id))["bill"]!;
        Assert.Equal(($"DB{_suffix}", $"DB{_suffix} Jewellers Pvt Ltd"), ((string)bill["seller"]!["name"]!, (string)bill["seller"]!["legalName"]!));
        Assert.Equal(("Draft ring", "AB12CD, EF34GH"), ((string)bill["lines"]![0]!["itemName"]!, (string)bill["lines"]![0]!["huids"]!));
    }

    [Fact]
    public async Task A_bill_posted_before_113_is_refused_before_a_copy_is_used()
    {
        var id = await PostedIdAsync(await NewTagAsync(2m));
        await using (var conn = Db.OpenClient(Client))
        {
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            // The superuser skips the D6 trigger to make the row look like one posted before 113.
            await conn.ExecuteAsync("SET LOCAL session_replication_role = replica", transaction: tx);
            await conn.ExecuteAsync("""
                UPDATE sales.invoice SET seller_name = NULL, seller_legal_name = NULL, seller_address = NULL, seller_phone = NULL,
                       seller_state_code = NULL, seller_gstin = NULL, seller_bis_no = NULL WHERE id = @id
                """, new { id }, tx);
            await tx.CommitAsync();
        }

        await AssertRefusedAsync(await SendPrintAsync(id), HttpStatusCode.UnprocessableEntity, MessageCodes.InvoiceNoSellerDetails);
        Assert.Empty(await CopiesAsync(id));
    }

    [Fact]
    public async Task The_gst_summary_adds_up_to_the_header_for_cgst_sgst_and_for_igst()
    {
        // Intra-state (branch 24, walk-in without a state) and inter-state (a party of state 27).
        var intra = await PrintOkAsync(await PostedIdAsync(await NewTagAsync(2m), await NewTagAsync(3.5m, "PER_GRAM", 450m)));
        var party = await NewPartyAsync("27", null);
        var inter = await PrintOkAsync(Id((await PostOkAsync(await PaidDraftAsync([await NewTagAsync(4m)], extra: new { partyId = party })))["bill"]!));

        foreach (var (print, igst) in new[] { (intra, false), (inter, true) })
        {
            var totals = print["bill"]!["totals"]!;
            var rows = print["taxSummary"]!.AsArray();
            var row = Assert.Single(rows); // one HSN, one rate
            Assert.Equal((decimal)totals["taxableTotal"]!, (decimal)row!["taxableValue"]!);
            Assert.Equal((decimal)totals["cgstTotal"]!, (decimal)row["cgstAmount"]!);
            Assert.Equal((decimal)totals["sgstTotal"]!, (decimal)row["sgstAmount"]!);
            Assert.Equal((decimal)totals["igstTotal"]!, (decimal)row["igstAmount"]!);
            Assert.Equal(igst, (decimal)row["igstAmount"]! > 0m);
            Assert.Equal(igst, (decimal)row["cgstAmount"]! == 0m);

            var lines = print["bill"]!["lines"]!.AsArray();
            var sums = print["sums"]!;
            Assert.Equal(lines.Count, (int)sums["pieces"]!);
            Assert.Equal(lines.Sum(l => (decimal)l!["grossWt"]!), (decimal)sums["grossWt"]!);
            Assert.Equal((decimal)totals["taxableTotal"]!, (decimal)sums["taxableValue"]!);
        }
    }

    [Fact]
    public async Task The_print_answer_holds_no_pan()
    {
        var party = await NewPartyAsync("24", null, pan: true);
        var id = Id((await PostOkAsync(await PaidDraftAsync([await NewTagAsync(2m)], extra: new { partyId = party })))["bill"]!);

        var text = await (await SendPrintAsync(id)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("pan", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PanLast4, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UPDATE sales.invoice_print SET copy_no = 9")]
    [InlineData("DELETE FROM sales.invoice_print")]
    public async Task The_app_login_can_neither_change_nor_delete_a_copy(string sql)
    {
        await PrintOkAsync(await PostedIdAsync(await NewTagAsync(2m)));
        await using var conn = Db.OpenAppClient(Client);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql));
        Assert.Equal("42501", ex.SqlState); // the privilege is missing, before the trigger runs
    }

    [Theory]
    [InlineData("UPDATE sales.invoice_print SET copy_no = 9")]
    [InlineData("DELETE FROM sales.invoice_print")]
    [InlineData("TRUNCATE sales.invoice_print")]
    public async Task Not_even_the_owner_login_changes_a_copy(string sql)
    {
        await PrintOkAsync(await PostedIdAsync(await NewTagAsync(2m)));
        await using var conn = Db.OpenClient(Client);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql));
        Assert.Equal("CFV04", ex.SqlState);
    }
}
