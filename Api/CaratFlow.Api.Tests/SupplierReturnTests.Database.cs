using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>The guards of migration 135 themselves: plain SQL as the API's own login, as if the API's checks were not there.</summary>
public sealed partial class SupplierReturnTests
{
    [Fact]
    public async Task The_database_works_out_the_share_moves_the_piece_and_writes_the_account_by_itself()
    {
        var (_, tags) = await BillRAsync();
        await CommitAsync(async (conn, _) =>
        {
            var back = await InsertReturnAsync(conn, 26276.79m, 788.30m, tag: tags[0], gross: 4.120m);
            await conn.ExecuteAsync("SET CONSTRAINTS ALL IMMEDIATE");
            Assert.Matches($"^{_prefix}/G2728/000001$", await conn.ExecuteScalarAsync<string>("SELECT return_no FROM purchase.goods_return WHERE id = @back", new { back }));
            Assert.Equal((26276.79m, 788.30m, 4.120m), await conn.QuerySingleAsync<(decimal, decimal, decimal)>(
                "SELECT share_goods, share_gst, counted_net_wt FROM purchase.goods_return_line WHERE return_id = @back", new { back }));
            Assert.Equal(-27065.09m, await conn.ExecuteScalarAsync<decimal>("SELECT amount FROM purchase.account_entry WHERE return_id = @back", new { back }));
            Assert.Equal(("SENT_BACK", _branch, null), await conn.QuerySingleAsync<(string, long?, long?)>(
                "SELECT movement_type, from_branch_id, to_branch_id FROM inventory.stock_movement WHERE tag_id = @tag ORDER BY id DESC LIMIT 1", new { tag = tags[0] }));
        });
        Assert.Equal("SENT_BACK", await StatusAsync(tags[0]));
    }

    [Fact]
    public async Task What_a_return_may_not_do_is_refused_by_the_database_too()
    {
        var (bill, tags) = await BillRAsync();
        async Task FailsAsync(string state, Func<NpgsqlConnection, Task> run, string login = RoleLogins.Owner) =>
            Assert.Equal(state, (await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(async conn =>
            {
                await run(conn);
                return await conn.ExecuteAsync("SET CONSTRAINTS ALL IMMEDIATE"); // the check of COMMIT, now
            }, login))).SqlState);

        foreach (var login in new[] { RoleLogins.Cashier, RoleLogins.Auditor, RoleLogins.Staff })
            await FailsAsync("CFB02", c => InsertReturnAsync(c, 26276.79m, 788.30m, tag: tags[0], gross: 4.120m), login);
        await FailsAsync("CFB15", c => InsertReturnAsync(c, 26276.80m, 788.30m, tag: tags[0], gross: 4.120m));                      // above the share
        await FailsAsync("CFB15", c => InsertReturnAsync(c, 26276.79m, 788.31m, tag: tags[0], gross: 4.120m, reason: "x"));         // GST raised
        await FailsAsync("CFB15", c => InsertReturnAsync(c, 26000m, 788.30m, tag: tags[0], gross: 4.120m, reason: "x"));            // GST not in proportion
        await FailsAsync("CFB15", c => InsertReturnAsync(c, 26000m, 780.00m, tag: tags[0], gross: 4.120m));                         // less without a reason
        await FailsAsync("CFB16", c => InsertReturnAsync(c, 26276.79m, 788.30m, tag: tags[0], gross: 4.131m));                      // 0.011 g off
        await FailsAsync("CFB14", c => InsertReturnAsync(c, 1m, 0m, line: bill.Lines[0], pieces: 1, gross: 1m, reason: "x"));       // everything is tagged
        await FailsAsync("CFB13", c => InsertReturnAsync(c, 26276.79m, 788.30m, tag: tags[0], gross: 4.120m, total: 1m));           // does not add up
        await FailsAsync("CFB13", c => InsertReturnAsync(c, 1m, 0m, tag: tags[0], gross: 4.120m, supplier: _otherSupplier ??= NewSupplierAsync().Result));
        await FailsAsync("CFS01", c => c.ExecuteAsync($"UPDATE inventory.tag SET status = 'SENT_BACK' WHERE id = {tags[0]}"));      // no return names it

        await CommitAsync((c, _) => InsertReturnAsync(c, 26276.79m, 788.30m, tag: tags[0], gross: 4.120m));
        await FailsAsync("CFB13", c => InsertReturnAsync(c, 26276.79m, 788.30m, tag: tags[0], gross: 4.120m));                      // a second time
        await FailsAsync("CFS01", c => c.ExecuteAsync($"UPDATE inventory.tag SET status = 'IN_STOCK' WHERE id = {tags[0]}"));       // not taken back
        await FailsAsync("CFB13", c => c.ExecuteAsync("INSERT INTO purchase.goods_return_line (return_id, line_no, kind, tag_id, gross_wt, goods_amount, gst_amount) "
            + $"SELECT max(id), 2, 'TAG', {tags[1]}, 5.35, 1, 0 FROM purchase.goods_return"));                                       // a line added later
        await FailsAsync("CFB18", c => c.ExecuteAsync(MoneyBackSql(1m)));                                                           // no advance: the bill is open
    }

    private long? _otherSupplier;

    [Fact]
    public async Task Nobody_changes_deletes_or_invents_a_row()
    {
        var (_, tags) = await BillRAsync();
        await CommitAsync((c, _) => InsertReturnAsync(c, 26276.79m, 788.30m, tag: tags[0], gross: 4.120m));
        foreach (var sql in new[]
        {
            "UPDATE purchase.goods_return SET total_amount = 1", "DELETE FROM purchase.goods_return", "TRUNCATE purchase.goods_return CASCADE",
            "UPDATE purchase.goods_return_line SET goods_amount = 1", "DELETE FROM purchase.goods_return_line", "DELETE FROM purchase.goods_return_print",
            "UPDATE purchase.credit_note SET note_no = 'x'", "DELETE FROM purchase.money_back", "UPDATE purchase.valid_return_line SET goods_amount = 1",
            "INSERT INTO purchase.goods_return_number_series VALUES (1, 2030, 5)", "UPDATE purchase.money_back_number_series SET last_no = 1",
            "INSERT INTO purchase.account_entry (supplier_id, branch_id, business_day, kind, amount, return_id, created_at, created_by) SELECT supplier_id, branch_id, business_day, 'RETURN', -1, id, NOW(), created_by FROM purchase.goods_return LIMIT 1",
            $"SELECT purchase.move_returned_tag({tags[1]}, 1, FALSE)",
        }) await DbRefusesAsync("42501", sql);
        foreach (var sql in new[] { "UPDATE purchase.goods_return SET total_amount = 1", "DELETE FROM purchase.goods_return_line", "TRUNCATE purchase.goods_return_print", "TRUNCATE purchase.credit_note", "TRUNCATE purchase.goods_return CASCADE" })
            await DbRefusesAsync("CFB01", sql, owner: true);
    }

    /// <summary>
    /// The trap of 132: a cancel locked the bill's lines and then the supplier, a return of untagged pieces does the opposite. Held at
    /// the worst moment, they come one after the other: no deadlock (40P01), and the second sees what the first did.
    /// </summary>
    [Fact]
    public async Task A_cancel_meets_a_return_of_untagged_pieces_without_waiting_in_a_circle()
    {
        var bill = await BillAsync([(3, 30m, 90000m)]);
        await using var one = await AppConnectionAsync();
        await using var tx = await one.BeginTransactionAsync();
        await ActAsAsync(one);
        await one.ExecuteAsync("SELECT 1 FROM core.parties WHERE id = @_supplier FOR NO KEY UPDATE", new { _supplier });
        var cancel = _shop.SendJsonAsync($"{Url}/{bill.Id}/cancel", new { reason = "Typed wrong" }, _manager);
        await Task.Delay(300); // it waits for the supplier now, and must not hold the line
        await InsertReturnAsync(one, 30000m, 900m, line: bill.Lines[0], pieces: 1, gross: 10m);
        await tx.CommitAsync();
        await RefusedAsync(await cancel, System.Net.HttpStatusCode.Conflict, "PURCHASE_HAS_RETURNS");
    }

    /// <summary>The trap of the order: correcting a tag's weight holds the TAG and waits for its bill LINE. A return of that line's pieces must not hold the line while it waits for a tag.</summary>
    [Fact]
    public async Task A_return_of_a_tag_never_locks_its_bill_line()
    {
        var (bill, tags) = await BillRAsync();
        await using var one = await AppConnectionAsync();
        await using var tx = await one.BeginTransactionAsync();
        await ActAsAsync(one);
        await InsertReturnAsync(one, 26276.79m, 788.30m, tag: tags[0], gross: 4.120m);
        await using var two = Db.OpenClient(Client); // the owner: only it may ask for a row lock by hand
        await two.OpenAsync();
        await using var tx2 = await two.BeginTransactionAsync();
        Assert.Equal(bill.Lines[0], await two.ExecuteScalarAsync<long>("SELECT id FROM purchase.bill_line WHERE id = @l FOR UPDATE NOWAIT", new { l = bill.Lines[0] }));
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    /// <summary>Bill R of the plan: 4.120 + 5.350 + 7.777 = 17.247 g for ₹1,09,999.00, GST ₹3,299.97, all three tagged.</summary>
    private async Task<(Billed Bill, long[] Tags)> BillRAsync(decimal other = 0m, decimal? gst = null, decimal roundOff = 0m, string? payBy = null, string? huid = null)
    {
        var bill = await BillAsync([(3, 17.247m, 109999m)], other, gst, roundOff, payBy);
        return (bill, [await TagAsync(bill.Lines[0], 4.120m, huid), await TagAsync(bill.Lines[0], 5.350m), await TagAsync(bill.Lines[0], 7.777m)]);
    }

    private async Task<long> InsertReturnAsync(NpgsqlConnection conn, decimal goods, decimal gst, long? tag = null, long? line = null, int pieces = 1, decimal gross = 1m,
        string? reason = null, decimal? total = null, long? supplier = null)
    {
        var id = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO purchase.goods_return (branch_id, save_key, business_day, supplier_id, pieces, missing_pieces, goods_amount, gst_amount, total_amount)
            VALUES (@_branch, gen_random_uuid(), '2027-06-10', @Supplier, @pieces, 0, @Goods, @Gst, @Goods + @Gst) RETURNING id
            """, new { _branch, Supplier = supplier ?? _supplier, pieces, Goods = total ?? goods, Gst = total is null ? gst : 0m });
        await conn.ExecuteAsync("""
            INSERT INTO purchase.goods_return_line (return_id, line_no, kind, tag_id, bill_line_id, pieces, gross_wt, goods_amount, gst_amount, reason)
            VALUES (@id, 1, @Kind, @tag, @line, @pieces, @gross, @goods, @gst, @reason)
            """, new { id, Kind = tag is null ? "UNTAGGED" : "TAG", tag, line, pieces, gross, goods, gst, reason });
        return id;
    }

    private string MoneyBackSql(decimal amount) =>
        "INSERT INTO purchase.money_back (branch_id, save_key, business_day, supplier_id, mode, amount) "
        + $"VALUES ({_branch}, gen_random_uuid(), '2027-06-10', {_supplier}, 'CASH', {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)})";

    private async Task<NpgsqlConnection> AppConnectionAsync()
    {
        var conn = Db.OpenAppClient(Client);
        await conn.OpenAsync();
        return conn;
    }

    private static Task ActAsAsync(NpgsqlConnection conn, string login = RoleLogins.Owner) =>
        conn.ExecuteAsync("SELECT set_config('app.current_user_id', (SELECT id FROM core.users WHERE lower(username) = lower(@login)), true)", new { login });

    private async Task CommitAsync(Func<NpgsqlConnection, NpgsqlTransaction, Task> run)
    {
        await using var conn = await AppConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsAsync(conn);
        await run(conn, tx);
        await tx.CommitAsync();
    }

    /// <summary>One statement as the API's own login and a user of this shop; always rolled back.</summary>
    private async Task<T> AsAppAsync<T>(Func<NpgsqlConnection, Task<T>> run, string login = RoleLogins.Owner, bool owner = false)
    {
        await using var conn = owner ? Db.OpenClient(Client) : Db.OpenAppClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await ActAsAsync(conn, login);
        return await run(conn);
    }

    private async Task DbRefusesAsync(string state, string sql, bool owner = false, string login = RoleLogins.Owner)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => AsAppAsync(conn => conn.ExecuteAsync(sql), login, owner));
        Assert.True(error.SqlState == state, $"{sql}: expected {state}, got {error.SqlState} {error.MessageText}");
    }
}
