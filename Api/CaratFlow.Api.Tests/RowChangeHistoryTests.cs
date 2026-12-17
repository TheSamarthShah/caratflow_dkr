using System.Globalization;
using System.Net;
using System.Text.Json;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Core.Audit;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Row change history (D15, migration 109) against the real triggers: what is recorded, who and where, secrets,
/// append-only, rollback, TRUNCATE, and the change history report over HTTP. Writes use raw SQL on purpose: the
/// trigger must record it exactly like a save through the API. Each test works on rows it creates itself.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RowChangeHistoryTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly HttpClient _http = db.App.CreateClient();
    private TestClient Client => db.ClientA;

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Task.CompletedTask;

    private sealed record Change(string Operation, string Changes, string? UserId, long? BranchId, string DbRole, long TxId);

    private static string NewCode(string prefix) => $"{prefix}{Guid.NewGuid().ToString("N")[..10]}";

    /// <summary>Runs <paramref name="work"/> in one transaction as <paramref name="userId"/> (null = no app user).</summary>
    private async Task<T> InTransactionAsync<T>(
        string? userId, long? branchId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, bool commit = true)
    {
        await using var conn = db.OpenClient(Client);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        if (userId is not null)
        {
            await conn.ExecuteAsync(
                "SELECT set_config('app.current_user_id', @U, true), set_config('app.current_branch_id', @B, true)",
                new { U = userId, B = branchId?.ToString(CultureInfo.InvariantCulture) ?? "" }, tx);
        }
        var result = await work(conn, tx);
        if (commit) await tx.CommitAsync();
        else await tx.RollbackAsync();
        return result;
    }

    private Task<long> InsertPartyAsync(string? userId, long? branchId, string code, bool commit = true) =>
        InTransactionAsync(userId, branchId, (conn, tx) => conn.ExecuteScalarAsync<long>(
            "INSERT INTO core.parties (party_code, name, is_customer) VALUES (@C, 'First name', TRUE) RETURNING id",
            new { C = code }, tx), commit);

    private Task<int> ExecAsync(string? userId, long? branchId, string sql, object? param = null) =>
        InTransactionAsync(userId, branchId, (conn, tx) => conn.ExecuteAsync(sql, param, tx));

    private async Task<List<Change>> HistoryAsync(string table, object key)
    {
        await using var conn = db.OpenClient(Client);
        return (await conn.QueryAsync<Change>("""
            SELECT operation AS "Operation", changes::text AS "Changes", user_id AS "UserId", branch_id AS "BranchId",
                   db_role AS "DbRole", tx_id AS "TxId"
            FROM audit.row_change WHERE table_name = @T AND row_key = @K ORDER BY id
            """, new { T = table, K = Convert.ToString(key, CultureInfo.InvariantCulture) })).AsList();
    }

    private static Dictionary<string, JsonElement> Parse(string changes) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(changes)!;

    private static async Task<PostgresException> Refused(Func<Task> action) => await Assert.ThrowsAsync<PostgresException>(action);

    // ---- what is recorded --------------------------------------------------------------------------------

    [Fact]
    public async Task An_update_records_only_the_changed_columns_with_old_and_new_values()
    {
        var id = await InsertPartyAsync(Client.UserId, Client.HomeBranchId, NewCode("RH"));

        await ExecAsync(Client.UserId, Client.HomeBranchId,
            "UPDATE core.parties SET name = 'Second name', city = city, credit_limit_inr = 0.00 WHERE id = @Id", new { Id = id });
        // Same values again (0 = 0.00 as numbers): only the audit trigger's columns move, so no history row.
        await ExecAsync(Client.UserId, Client.HomeBranchId,
            "UPDATE core.parties SET name = 'Second name', credit_limit_inr = 0 WHERE id = @Id", new { Id = id });

        var history = await HistoryAsync("core.parties", id);
        Assert.Equal(["INSERT", "UPDATE"], history.Select(h => h.Operation));

        var update = Parse(history[1].Changes);
        Assert.Equal(["name"], update.Keys);
        Assert.Equal("First name", update["name"].GetProperty("old").GetString());
        Assert.Equal("Second name", update["name"].GetProperty("new").GetString());

        // INSERT: every non-null value as "new"; null columns and noise columns are left out.
        var insert = Parse(history[0].Changes);
        Assert.Equal("First name", insert["name"].GetProperty("new").GetString());
        Assert.False(insert["name"].TryGetProperty("old", out _));
        foreach (var noise in new[] { "created_at", "created_by", "updated_at", "updated_by", "row_version", "trade_name" })
            Assert.False(insert.ContainsKey(noise), noise);
    }

    [Fact]
    public async Task User_and_branch_come_from_the_session_and_a_change_without_a_user_is_recorded_as_system()
    {
        var id = await InsertPartyAsync(Client.SecondUserId, Client.OtherBranchId, NewCode("RU"));

        // No set_config at all (psql, the CLI): still recorded, with no user and no branch.
        await ExecAsync(null, null, "UPDATE core.parties SET city = 'Surat' WHERE id = @Id", new { Id = id });

        // Two statements in one transaction share the transaction id.
        await InTransactionAsync(Client.UserId, Client.HomeBranchId, async (conn, tx) =>
        {
            await conn.ExecuteAsync("UPDATE core.parties SET city = 'Rajkot' WHERE id = @Id", new { Id = id }, tx);
            return await conn.ExecuteAsync("UPDATE core.parties SET phone = '9825011122' WHERE id = @Id", new { Id = id }, tx);
        });

        var history = await HistoryAsync("core.parties", id);
        Assert.Equal(4, history.Count);
        Assert.Equal((Client.SecondUserId, Client.OtherBranchId), (history[0].UserId, history[0].BranchId));
        Assert.Equal((null, null), (history[1].UserId, history[1].BranchId));
        Assert.False(string.IsNullOrEmpty(history[1].DbRole));
        Assert.Equal((Client.UserId, Client.HomeBranchId), (history[2].UserId, history[2].BranchId));
        Assert.Equal(history[2].TxId, history[3].TxId);
        Assert.NotEqual(history[1].TxId, history[2].TxId);
    }

    [Fact]
    public async Task A_rolled_back_save_leaves_no_history()
    {
        var id = await InsertPartyAsync(Client.UserId, Client.HomeBranchId, NewCode("RB"), commit: false);
        Assert.Empty(await HistoryAsync("core.parties", id));
    }

    // ---- secrets -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Pan_and_password_hash_values_never_reach_the_history()
    {
        const string pan = "ABCDE1234F";
        var owner = (await _http.LoginAsAsync(Client, RoleLogins.Owner)).AccessToken;
        var code = NewCode("RP");
        var saved = await _http.SendJsonAsync("/api/parties/save", new
        {
            add = new[] { new { partyCode = code, name = "Pan Party", isCustomer = true, isActive = true, pan, panChanged = true } },
        }, owner);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var id = (await saved.ReadAsync<MasterSaveResponse<long>>()).Data!.InsertedKeys[0];

        await using var conn = db.OpenClient(Client);
        var (enc, hmac) = await conn.QuerySingleAsync<(byte[] Enc, byte[] Hmac)>(
            "SELECT pan_enc, pan_hmac FROM core.parties WHERE id = @Id", new { Id = id });

        // A second PAN: the update must say "changed" and nothing else about it.
        var version = await conn.ExecuteScalarAsync<int>("SELECT row_version FROM core.parties WHERE id = @Id", new { Id = id });
        var updated = await _http.SendJsonAsync("/api/parties/save", new
        {
            update = new[] { new { id, partyCode = code, name = "Pan Party", isCustomer = true, isActive = true, pan = "PQRST6789K", panChanged = true, rowVersion = version } },
        }, owner);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var (enc2, hmac2) = await conn.QuerySingleAsync<(byte[] Enc, byte[] Hmac)>(
            "SELECT pan_enc, pan_hmac FROM core.parties WHERE id = @Id", new { Id = id });

        var history = await HistoryAsync("core.parties", id);
        Assert.Equal(["INSERT", "UPDATE"], history.Select(h => h.Operation));
        var all = string.Join("\n", history.Select(h => h.Changes));
        foreach (var bytes in new[] { enc, hmac, enc2, hmac2 })
        {
            Assert.DoesNotContain(Convert.ToHexString(bytes), all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToBase64String(bytes), all, StringComparison.Ordinal);
        }
        Assert.DoesNotContain(pan, all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PQRST6789K", all, StringComparison.OrdinalIgnoreCase);

        foreach (var change in history.Select(h => Parse(h.Changes)))
        {
            Assert.Equal("""{"changed":true}""", change["pan_enc"].GetRawText().Replace(" ", ""));
            Assert.Equal("""{"changed":true}""", change["pan_hmac"].GetRawText().Replace(" ", ""));
        }
        // The last four characters are shown on screen anyway (XXXXXX789K), so they are recorded normally.
        Assert.Equal("789K", Parse(history[1].Changes)["pan_last4"].GetProperty("new").GetString());

        // password_hash is hidden on every table, whoever writes it.
        const string hash = "pbkdf2-test-hash-never-stored";
        await ExecAsync(null, null, "UPDATE core.users SET password_hash = @H WHERE id = @U", new { H = hash, U = Client.UserId });
        var users = string.Join("\n", (await HistoryAsync("core.users", Client.UserId)).Select(h => h.Changes));
        Assert.DoesNotContain(hash, users, StringComparison.Ordinal);
        Assert.Contains("password_hash", users, StringComparison.Ordinal);
    }

    // ---- append-only and TRUNCATE --------------------------------------------------------------------------

    [Fact]
    public async Task The_history_refuses_update_delete_and_truncate()
    {
        var id = await InsertPartyAsync(Client.UserId, Client.HomeBranchId, NewCode("RA"));
        await using var conn = db.OpenClient(Client);
        var changeId = await conn.ExecuteScalarAsync<long>(
            "SELECT id FROM audit.row_change WHERE table_name = 'core.parties' AND row_key = @K", new { K = id.ToString(CultureInfo.InvariantCulture) });

        foreach (var sql in new[]
                 {
                     "UPDATE audit.row_change SET user_id = 'someone-else' WHERE id = @Id",
                     "DELETE FROM audit.row_change WHERE id = @Id",
                     "TRUNCATE audit.row_change",
                 })
        {
            var ex = await Refused(() => conn.ExecuteAsync(sql, new { Id = changeId }));
            Assert.Equal(PostgresErrorMap.HistoryAppendOnly, ex.SqlState);
        }
        Assert.Single(await HistoryAsync("core.parties", id));
    }

    [Fact]
    public async Task A_table_with_history_refuses_truncate()
    {
        // system_settings: no table references it, so the FK check (which runs before the trigger) can't answer first.
        var ex = await Refused(() => InTransactionAsync<int>(null, null,
            (conn, tx) => conn.ExecuteAsync("TRUNCATE core.system_settings", transaction: tx), commit: false));
        Assert.Equal(PostgresErrorMap.HistoryTruncateRefused, ex.SqlState);
    }

    [Fact]
    public async Task Every_table_of_the_report_list_has_both_history_triggers_and_no_other_table_has_them()
    {
        await using var conn = db.OpenClient(Client);
        var tables = (await conn.QueryAsync<(string Table, string Trigger)>("""
            SELECT n.nspname || '.' || c.relname, t.tgname
            FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE t.tgname IN ('trg_row_history', 'trg_row_history_truncate') AND NOT t.tgisinternal
            """)).ToLookup(r => r.Table, r => r.Trigger);

        Assert.Equal(ChangeHistoryTables.All.Order(), tables.Select(g => g.Key).Order());
        foreach (var table in tables) Assert.Equal(["trg_row_history", "trg_row_history_truncate"], table.Order());
    }

    [Fact]
    public async Task Attach_refuses_a_table_without_primary_key_and_an_unknown_column()
    {
        var noKey = await Refused(() => InTransactionAsync<int>(null, null, async (conn, tx) =>
        {
            await conn.ExecuteAsync("CREATE TABLE core.tmp_no_pk (x INT)", transaction: tx);
            return await conn.ExecuteAsync("CALL audit.attach_row_history('core.tmp_no_pk')", transaction: tx);
        }, commit: false));
        Assert.Contains("no primary key", noKey.MessageText, StringComparison.Ordinal);

        var typo = await Refused(() => InTransactionAsync<int>(null, null, (conn, tx) =>
            conn.ExecuteAsync("CALL audit.attach_row_history('core.units', p_hidden => ARRAY['pan_encc'])", transaction: tx), commit: false));
        Assert.Contains("pan_encc", typo.MessageText, StringComparison.Ordinal);
    }

    // ---- report --------------------------------------------------------------------------------------------

    private async Task<HttpResponseMessage> ReportAsync(string token, object body) =>
        await _http.SendJsonAsync("/api/audit/history", body, token);

    [Fact]
    public async Task Report_shows_a_create_as_one_line_and_an_update_per_changed_column()
    {
        var id = await InsertPartyAsync(Client.UserId, Client.HomeBranchId, NewCode("RR"));
        await ExecAsync(Client.SecondUserId, Client.HomeBranchId,
            "UPDATE core.parties SET name = 'Renamed', city = 'Vadodara' WHERE id = @Id", new { Id = id });
        await ExecAsync(null, null, "UPDATE core.parties SET phone = '9000000001' WHERE id = @Id", new { Id = id });

        var auditor = (await _http.LoginAsAsync(Client, RoleLogins.Auditor)).AccessToken;
        var response = await ReportAsync(auditor, new { tableName = "core.parties", rowKey = id.ToString(CultureInfo.InvariantCulture) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = (await response.ReadAsync<List<ChangeHistoryRow>>()).Data!;

        // Newest first; within one change by column name. The create is ONE line, its values stay in row_change.
        (string Action, string? Column, string? Old, string? New, string? User)[] expected =
        [
            (ChangeHistoryActions.Changed, "phone", null, "9000000001", null),
            (ChangeHistoryActions.Changed, "city", null, "Vadodara", Client.SecondUserId),
            (ChangeHistoryActions.Changed, "name", "First name", "Renamed", Client.SecondUserId),
            (ChangeHistoryActions.Created, null, null, null, Client.UserId),
        ];
        Assert.Equal(expected, rows.Select(r => (r.Action, r.ColumnName, r.OldValue, r.NewValue, r.UserId)));
        Assert.Equal("Test Manager", rows[1].UserName);
        Assert.All(rows, r => Assert.Equal("core.parties", r.TableName));
    }

    [Fact]
    public async Task Report_filters_by_indian_calendar_day()
    {
        // 18:45 UTC on 10 March = 00:15 IST on 11 March. Written straight into the history: an INSERT is allowed
        // (the table owner can do this today; the planned non-owner API role could not, see D15).
        var key = NewCode("ist");
        await using (var conn = db.OpenClient(Client))
        {
            await conn.ExecuteAsync("""
                INSERT INTO audit.row_change (table_name, row_key, operation, changes, changed_at)
                VALUES ('core.units', @K, 'INSERT', '{"code": {"new": "X"}}', '2026-03-10T18:45:00Z')
                """, new { K = key });
        }

        var owner = (await _http.LoginAsAsync(Client, RoleLogins.Owner)).AccessToken;
        async Task<int> CountOn(string day)
        {
            var response = await ReportAsync(owner, new { rowKey = key, fromDate = day, toDate = day });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.ReadAsync<List<ChangeHistoryRow>>()).Data!.Count;
        }

        Assert.Equal(1, await CountOn("2026-03-11"));
        Assert.Equal(0, await CountOn("2026-03-10"));
    }

    [Fact]
    public async Task Report_needs_audit_view_and_a_known_table()
    {
        var cashier = (await _http.LoginAsync(Client)).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await ReportAsync(cashier, new { })).StatusCode);

        var manager = (await _http.LoginAsAsync(Client, RoleLogins.Manager)).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await ReportAsync(manager, new { })).StatusCode);

        var admin = (await _http.LoginAsAsync(Client, RoleLogins.Admin)).AccessToken;
        var bad = await ReportAsync(admin, new { tableName = "core.daily_rates" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal([(MessageCodes.AuditTableInvalid, "tableName")],
            (await bad.ReadAsync<object>()).Messages.Select(m => (m.Code, m.Field)));

        var tooLong = await ReportAsync(admin, new { fromDate = "2025-01-01", toDate = "2026-06-01" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
    }
}
