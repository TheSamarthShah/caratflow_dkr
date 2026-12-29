using System.Net;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// D17: the API's database login caratflow_app (migrations 111 client, 007 control) can change data but not the
/// rules: no DDL, no trigger switch, no history forgery. The rest of the suite already runs the API on this login,
/// so every existing test also proves the grants are complete. Here: what it must NOT do, and the startup check.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AppRoleTests(PostgresFixture db)
{
    private const string InsufficientPrivilege = "42501";

    private TestClient Client => db.ClientA;

    /// <summary>Runs <paramref name="sql"/> on client A as caratflow_app and returns the PostgreSQL error code.</summary>
    private async Task<string> RefusedAsAppAsync(string sql)
    {
        await using var conn = db.OpenAppClient(Client);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql));
        return ex.SqlState;
    }

    [Theory]
    [InlineData("ALTER TABLE core.parties DISABLE TRIGGER ALL")]
    [InlineData("ALTER TABLE audit.row_change DISABLE TRIGGER USER")]
    [InlineData("ALTER TABLE core.parties ADD COLUMN sneaky INT")]
    [InlineData("DROP TABLE audit.row_change")]
    [InlineData("TRUNCATE core.parties")]
    [InlineData("CREATE TABLE core.sneaky (id INT)")]
    [InlineData("CREATE SCHEMA sneaky")]
    [InlineData("SET session_replication_role = replica")]
    [InlineData("CALL audit.attach_row_history('core.units')")]
    public async Task App_login_cannot_change_the_rules(string sql) =>
        Assert.Equal(InsufficientPrivilege, await RefusedAsAppAsync(sql));

    [Theory]
    [InlineData("UPDATE audit.row_change SET user_id = 'someone-else'")]
    [InlineData("DELETE FROM audit.row_change")]
    [InlineData("""
        INSERT INTO audit.row_change (table_name, row_key, operation, changes)
        VALUES ('core.parties', '1', 'UPDATE', '{"name": {"old": "a", "new": "b"}}')
        """)]
    public async Task App_login_cannot_edit_or_forge_history(string sql) =>
        // 42501 = the privilege is missing, before any trigger runs (CFH01 would mean only the trigger stopped it).
        Assert.Equal(InsufficientPrivilege, await RefusedAsAppAsync(sql));

    [Theory]
    [InlineData("UPDATE inventory.stock_movement SET reason = 'x'")]
    [InlineData("DELETE FROM inventory.stock_movement")]
    [InlineData("UPDATE core.daily_rates SET sell_rate_per_gram = 1")]
    [InlineData("DELETE FROM core.daily_rates")]
    public async Task Append_only_tables_have_no_update_or_delete_privilege(string sql) =>
        Assert.Equal(InsufficientPrivilege, await RefusedAsAppAsync(sql));

    [Fact]
    public async Task App_login_cannot_write_clients_in_the_control_db()
    {
        await using var conn = new NpgsqlConnection(db.AppControlConnectionString);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(
            "UPDATE control.client SET status = 'ACTIVE' WHERE code = 'CLA'"));
        Assert.Equal(InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    public async Task A_party_saved_through_the_api_still_writes_history_as_the_app_login()
    {
        var http = db.App.CreateClient();
        var token = (await http.LoginAsAsync(Client, RoleLogins.Owner)).AccessToken;
        var code = $"AR{Guid.NewGuid().ToString("N")[..8]}".ToUpperInvariant();

        var response = await http.SendJsonAsync("/api/parties/save", new
        {
            add = new[] { new { partyCode = code, name = "App Role Party", isCustomer = true, isActive = true } },
            update = Array.Empty<object>(),
            delete = Array.Empty<object>(),
        }, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var conn = db.OpenClient(Client);
        var history = (await conn.QueryAsync<(string Operation, string? UserId, string DbRole)>("""
            SELECT h.operation, h.user_id, h.db_role
            FROM audit.row_change h JOIN core.parties p ON h.row_key = p.id::text
            WHERE h.table_name = 'core.parties' AND p.party_code = @Code
            """, new { Code = code })).ToList();

        var created = Assert.Single(history);
        Assert.Equal("INSERT", created.Operation);
        Assert.Equal("owner", created.UserId);
        Assert.Equal(DatabaseLogins.AppRole, created.DbRole); // the SECURITY DEFINER trigger wrote it for the app login
    }

    [Fact]
    public async Task A_table_added_by_a_later_migration_is_usable_by_the_app_login()
    {
        // As a later script would: the owner (the login that ran 111) creates a table in an existing schema.
        await using (var owner = db.OpenClient(Client))
        {
            await owner.ExecuteAsync("""
                CREATE TABLE core.later_master (
                    id   BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    name VARCHAR(40) NOT NULL)
                """);
        }
        try
        {
            await using (var app = db.OpenAppClient(Client))
            {
                var id = await app.ExecuteScalarAsync<long>("INSERT INTO core.later_master (name) VALUES ('a') RETURNING id");
                Assert.Equal(1, await app.ExecuteAsync("UPDATE core.later_master SET name = 'b' WHERE id = @id", new { id }));
                Assert.Equal("b", await app.ExecuteScalarAsync<string>("SELECT name FROM core.later_master WHERE id = @id", new { id }));
                Assert.Equal(1, await app.ExecuteAsync("DELETE FROM core.later_master WHERE id = @id", new { id }));
            }
            Assert.Empty(await AppRoleCheck.CheckClientAsync(AppConnectionString(Client)));
        }
        finally
        {
            await using var owner = db.OpenClient(Client);
            await owner.ExecuteAsync("DROP TABLE core.later_master");
        }
    }

    [Fact]
    public async Task The_check_names_the_missing_grant_and_the_fix_without_a_connection_string()
    {
        await using (var owner = db.OpenClient(Client))
            await owner.ExecuteAsync("REVOKE UPDATE ON core.units FROM caratflow_app; GRANT TRUNCATE ON core.branches TO caratflow_app");
        try
        {
            var problems = await AppRoleCheck.CheckClientAsync(AppConnectionString(Client));
            Assert.Contains($"{Client.DbName}: table core.units is missing UPDATE for caratflow_app", problems);
            Assert.Contains($"{Client.DbName}: table core.branches grants TRUNCATE to caratflow_app, which it must not have", problems);

            var message = AppRoleCheck.Describe(problems);
            Assert.Contains("migrate clients", message);
            AssertNoSecrets(message);
        }
        finally
        {
            await using var owner = db.OpenClient(Client);
            await owner.ExecuteAsync("GRANT UPDATE ON core.units TO caratflow_app; REVOKE TRUNCATE ON core.branches FROM caratflow_app");
        }
        Assert.Empty(await AppRoleCheck.CheckClientAsync(AppConnectionString(Client)));
    }

    /// <summary>
    /// A rollback: the journal holds a script this version doesn't have. A table it doesn't know may then hold fewer rights, with a
    /// warning; what it does know, and too many rights anywhere, are refused as before. Without such a script nothing is forgiven.
    /// </summary>
    [Fact]
    public async Task On_a_newer_schema_an_unknown_table_may_hold_fewer_rights_but_never_more()
    {
        await using var owner = db.OpenClient(Client);
        await owner.ExecuteAsync("CREATE TABLE core.later_log (id INT); REVOKE UPDATE, DELETE ON core.later_log FROM caratflow_app");
        const string journal = "CaratFlow.Api.Database.Scripts.999_Later.sql";
        try
        {
            var fewer = $"{Client.DbName}: table core.later_log is missing UPDATE, DELETE for caratflow_app";
            Assert.Equal([fewer], await AppRoleCheck.CheckClientAsync(AppConnectionString(Client)));

            await owner.ExecuteAsync("INSERT INTO public.schemaversions (scriptname, applied) VALUES (@journal, NOW())", new { journal });
            var warnings = new List<string>();
            Assert.Empty(await AppRoleCheck.CheckClientAsync(AppConnectionString(Client), default, warnings));
            Assert.Equal(2, warnings.Count);
            Assert.Contains("999_Later.sql", warnings[0]);
            Assert.Contains("core.later_log", warnings[1]);

            await owner.ExecuteAsync("GRANT TRUNCATE ON core.later_log TO caratflow_app; REVOKE INSERT ON purchase.payment FROM caratflow_app");
            var problems = await AppRoleCheck.CheckClientAsync(AppConnectionString(Client));
            Assert.Equal(2, problems.Count);
            Assert.Contains($"{Client.DbName}: table core.later_log grants TRUNCATE to caratflow_app, which it must not have", problems);
            Assert.Contains($"{Client.DbName}: table purchase.payment is missing INSERT for caratflow_app", problems);
        }
        finally
        {
            await owner.ExecuteAsync("DROP TABLE core.later_log; GRANT INSERT ON purchase.payment TO caratflow_app; DELETE FROM public.schemaversions WHERE scriptname = @journal", new { journal });
        }
        Assert.Empty(await AppRoleCheck.CheckClientAsync(AppConnectionString(Client)));
    }

    [Fact]
    public async Task The_check_passes_for_the_control_db_and_every_client()
    {
        Assert.Empty(await AppRoleCheck.CheckControlAsync(db.AppControlConnectionString));
        Assert.Empty(await AppRoleCheck.CheckClientAsync(AppConnectionString(db.ClientB)));
        Assert.Empty(await AppRoleCheck.CheckClientAsync(AppConnectionString(db.ClientC)));
    }

    [Fact]
    public async Task The_check_refuses_the_owner_login()
    {
        var problems = await AppRoleCheck.CheckControlAsync(db.ControlConnectionString);
        var problem = Assert.Single(problems);
        Assert.Contains("is a superuser", problem);
        Assert.Contains("must be 'caratflow_app'", problem);
    }

    [Fact]
    public void The_api_refuses_to_start_on_the_owner_login()
    {
        using var ownerApp = new CaratFlowApp(db.ControlConnectionString, db.ClientTemplate);
        var ex = Assert.ThrowsAny<Exception>(() => ownerApp.Server);
        var message = Flatten(ex);
        Assert.Contains("not ready (D17)", message);
        Assert.Contains("is a superuser", message);
        AssertNoSecrets(message);
    }

    [Fact]
    public async Task The_app_login_must_be_caratflow_app_with_a_strong_password()
    {
        var notApp = new NpgsqlConnectionStringBuilder(db.ControlConnectionString).ConnectionString;
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseLogins.EnsureAppLoginAsync(db.ControlConnectionString, notApp));

        var weak = new NpgsqlConnectionStringBuilder(db.AppControlConnectionString) { Password = "short" }.ConnectionString;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseLogins.EnsureAppLoginAsync(db.ControlConnectionString, weak));
        Assert.DoesNotContain("short", ex.Message.Replace("too short", "", StringComparison.Ordinal));
    }

    private string AppConnectionString(TestClient client) =>
        new NpgsqlConnectionStringBuilder(db.AppClientTemplate) { Database = client.DbName }.ConnectionString;

    private void AssertNoSecrets(string message)
    {
        Assert.DoesNotContain("Password=", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Host=", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(new NpgsqlConnectionStringBuilder(db.AppControlConnectionString).Password!, message);
        Assert.DoesNotContain(new NpgsqlConnectionStringBuilder(db.ControlConnectionString).Password!, message);
    }

    private static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException) parts.Add(e.Message);
        if (ex is AggregateException agg) parts.AddRange(agg.Flatten().InnerExceptions.Select(i => i.Message));
        return string.Join(" | ", parts);
    }
}
