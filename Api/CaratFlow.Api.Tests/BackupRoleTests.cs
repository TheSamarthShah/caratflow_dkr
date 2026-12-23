using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// O2: caratflow_backup (control script 008, client script 117), the login of the `backup` service. It must read
/// EVERYTHING pg_dump needs, in the control DB and every client DB, also tables and schemas created later, and
/// nothing else: no writes, no DDL, no TEMP, no password hashes from pg_authid. And the API refuses to run on it.
/// The full pg_dump + pg_restore with this login is proven by the drill (ops/drill), which has the PostgreSQL tools.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class BackupRoleTests(PostgresFixture db)
{
    private const string InsufficientPrivilege = "42501";
    private const string Control = "caratflow_control";

    private async Task<string> RefusedAsync(string dbName, string sql)
    {
        await using var conn = db.OpenBackup(dbName);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(sql));
        return ex.SqlState;
    }

    /// <summary>Every user table and sequence of <paramref name="dbName"/>, read for real (as pg_dump does: SELECT, then the sequence).</summary>
    private async Task AssertReadsEverythingAsync(string dbName)
    {
        List<string> tables, sequences;
        await using (var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.ClientTemplate) { Database = dbName }.ConnectionString))
        {
            tables = (await owner.QueryAsync<string>("""
                SELECT format('%I.%I', n.nspname, c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p') AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
                """)).AsList();
            sequences = (await owner.QueryAsync<string>("""
                SELECT format('%I.%I', n.nspname, c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind = 'S' AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
                """)).AsList();
        }
        Assert.NotEmpty(tables);

        await using var backup = db.OpenBackup(dbName);
        await backup.OpenAsync();
        // Names come from pg_class via format('%I'), not from input.
        foreach (var t in tables) await backup.ExecuteScalarAsync<long>($"SELECT count(*) FROM {t}");
        foreach (var s in sequences) await backup.ExecuteScalarAsync<long>($"SELECT last_value FROM {s}");
    }

    [Fact]
    public async Task Reads_every_table_and_sequence_of_the_control_db_and_every_client_db()
    {
        await AssertReadsEverythingAsync(Control);
        await AssertReadsEverythingAsync(db.ClientA.DbName);
        await AssertReadsEverythingAsync(db.ClientB.DbName);
    }

    [Fact]
    public async Task Reads_a_client_created_after_the_migration()
    {
        var late = await db.ProvisionClientAsync($"BK{Guid.NewGuid().ToString("N")[..6]}".ToUpperInvariant());
        await AssertReadsEverythingAsync(late.DbName);
    }

    [Fact]
    public async Task Reads_a_schema_table_and_sequence_created_later_by_the_owner_without_an_extra_grant()
    {
        // As a later migration would: the owner login creates a new schema with a table (global default privileges).
        await using (var owner = db.OpenClient(db.ClientA))
            await owner.ExecuteAsync("""
                CREATE SCHEMA later_bk;
                CREATE TABLE later_bk.things (id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, name TEXT);
                INSERT INTO later_bk.things (name) VALUES ('a');
                """);
        try
        {
            await using var backup = db.OpenBackup(db.ClientA.DbName);
            Assert.Equal(1, await backup.ExecuteScalarAsync<long>("SELECT count(*) FROM later_bk.things"));
            Assert.Equal(1, await backup.ExecuteScalarAsync<long>("SELECT last_value FROM later_bk.things_id_seq"));
            Assert.Equal(InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() =>
                backup.ExecuteAsync("INSERT INTO later_bk.things (name) VALUES ('b')"))).SqlState);
        }
        finally
        {
            await using var owner = db.OpenClient(db.ClientA);
            await owner.ExecuteAsync("DROP SCHEMA later_bk CASCADE");
        }
    }

    [Theory]
    [InlineData("SELECT rolpassword FROM pg_authid")]
    [InlineData("SELECT passwd FROM pg_shadow")]
    [InlineData("INSERT INTO core.units DEFAULT VALUES")]
    [InlineData("UPDATE core.parties SET name = name")]
    [InlineData("DELETE FROM core.parties")]
    [InlineData("TRUNCATE core.parties")]
    [InlineData("CREATE TABLE core.sneaky (id INT)")]
    [InlineData("CREATE TABLE public.sneaky (id INT)")]
    [InlineData("CREATE SCHEMA sneaky")]
    [InlineData("CREATE TEMP TABLE sneaky (id INT)")]
    [InlineData("CREATE DATABASE sneaky")]
    [InlineData("CREATE ROLE sneaky")]
    [InlineData("SET session_replication_role = replica")]
    [InlineData("CALL audit.attach_row_history('core.units')")]
    [InlineData("SELECT pg_read_file('/etc/passwd')")]
    [InlineData("COPY core.parties TO PROGRAM 'true'")]
    public async Task Cannot_write_create_or_read_password_hashes_in_a_client_db(string sql) =>
        Assert.Equal(InsufficientPrivilege, await RefusedAsync(db.ClientA.DbName, sql));

    [Theory]
    [InlineData("DROP TABLE core.parties")]
    [InlineData("ALTER TABLE core.parties ADD COLUMN sneaky INT")]
    [InlineData("ALTER TABLE core.parties DISABLE TRIGGER ALL")]
    public async Task Cannot_drop_or_alter_what_it_does_not_own(string sql) =>
        Assert.Equal(InsufficientPrivilege, await RefusedAsync(db.ClientA.DbName, sql));

    [Theory]
    [InlineData("UPDATE control.client SET status = 'ACTIVE'")]
    [InlineData("UPDATE control.client_login SET is_active = true")]
    [InlineData("DELETE FROM control.refresh_session")]
    [InlineData("DROP TABLE control.client")]
    [InlineData("CREATE TABLE control.sneaky (id INT)")]
    public async Task Cannot_write_or_create_in_the_control_db(string sql) =>
        Assert.Equal(InsufficientPrivilege, await RefusedAsync(Control, sql));

    [Fact]
    public async Task Owns_nothing_belongs_to_no_role_and_has_no_special_attribute()
    {
        await using var conn = db.OpenBackup(db.ClientA.DbName);
        var r = await conn.QuerySingleAsync<(bool Super, bool CreateRole, bool CreateDb, bool Replication, bool BypassRls, int Limit, long Memberships, bool Temp, bool OwnsDb)>("""
            SELECT r.rolsuper, r.rolcreaterole, r.rolcreatedb, r.rolreplication, r.rolbypassrls, r.rolconnlimit,
                   (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid),
                   has_database_privilege(current_database(), 'TEMP'),
                   pg_has_role(r.oid, d.datdba, 'MEMBER')
            FROM pg_roles r CROSS JOIN pg_database d
            WHERE r.rolname = current_user AND d.datname = current_database()
            """);
        Assert.Equal((false, false, false, false, false, 3, 0L, false, false), r);
        Assert.False(await conn.ExecuteScalarAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                           WHERE n.nspname NOT LIKE 'pg\_%' AND c.relowner = (SELECT oid FROM pg_roles WHERE rolname = current_user))
            """));
    }

    [Fact]
    public async Task The_startup_check_refuses_the_backup_login()
    {
        var problems = await AppRoleCheck.CheckControlAsync(
            new NpgsqlConnectionStringBuilder(db.BackupClientTemplate) { Database = Control }.ConnectionString);
        var problem = Assert.Single(problems);
        Assert.Contains("backup service's read-only login", problem);
        Assert.Contains("must be 'caratflow_app'", problem);
    }

    [Fact]
    public void The_api_refuses_to_start_on_the_backup_login()
    {
        var control = new NpgsqlConnectionStringBuilder(db.BackupClientTemplate) { Database = Control }.ConnectionString;
        using var backupApp = new CaratFlowApp(control, db.BackupClientTemplate);
        var ex = Assert.ThrowsAny<Exception>(() => backupApp.Server);
        var message = Flatten(ex);
        Assert.Contains("not ready (D17)", message);
        Assert.Contains("backup service's read-only login", message);
        Assert.DoesNotContain(new NpgsqlConnectionStringBuilder(db.BackupClientTemplate).Password!, message);
    }

    [Fact]
    public async Task The_startup_check_refuses_an_app_login_that_was_given_pg_read_all_data()
    {
        await using (var owner = db.OpenControl())
            await owner.ExecuteAsync("GRANT pg_read_all_data TO caratflow_app");
        try
        {
            var problem = Assert.Single(await AppRoleCheck.CheckControlAsync(db.AppControlConnectionString));
            Assert.Contains("is a member of pg_read_all_data", problem);
        }
        finally
        {
            await using var owner = db.OpenControl();
            await owner.ExecuteAsync("REVOKE pg_read_all_data FROM caratflow_app");
        }
        Assert.Empty(await AppRoleCheck.CheckControlAsync(db.AppControlConnectionString));
    }

    [Fact]
    public async Task The_backup_password_must_be_strong_and_differ_from_the_owner_and_app_passwords()
    {
        var owner = new NpgsqlConnectionStringBuilder(db.ControlConnectionString).Password!;
        var app = new NpgsqlConnectionStringBuilder(db.AppControlConnectionString).Password!;
        foreach (var bad in new[] { "replace_with_base64_24_bytes", "short", "has a space in it ok", owner, app })
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                DatabaseLogins.EnsureBackupLoginAsync(db.ControlConnectionString, bad, db.AppControlConnectionString));
            Assert.Contains("BACKUP_DB_PASSWORD", ex.Message);
            Assert.DoesNotContain(bad, ex.Message.Replace("too short", "", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_refresh_session_may_end_with_reason_restored()
    {
        await using var owner = db.OpenControl();
        var def = await owner.ExecuteScalarAsync<string>("""
            SELECT pg_get_constraintdef(oid) FROM pg_constraint
            WHERE conrelid = 'control.refresh_session'::regclass AND conname = 'ck_refresh_session_revoked_reason'
            """);
        Assert.Contains("'RESTORED'", def);
        Assert.Contains("'SIGN_OUT'", def);
        Assert.Equal(1, await owner.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM pg_constraint
            WHERE conrelid = 'control.refresh_session'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%SIGN_OUT%'
            """));
    }

    private static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException) parts.Add(e.Message);
        if (ex is AggregateException agg) parts.AddRange(agg.Flatten().InnerExceptions.Select(i => i.Message));
        return string.Join(" | ", parts);
    }
}
