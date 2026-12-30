using System.Text;
using CaratFlow.Api.Common.Clients;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Common.Data;

/// <summary>
/// D17, checked at API startup (and by the tests): the API's database login is <see cref="DatabaseLogins.AppRole"/>,
/// owns nothing, and has exactly the rights migrations 111 (client) and 007 (control) give it; and no script is pending.
/// Every check runs ON the app connection (<c>has_*_privilege</c> for <c>current_user</c>), so it sees what the API
/// will see. Problems name the database, the object and the missing or extra right; never a connection string.
/// </summary>
public static class AppRoleCheck
{
    private const string Select = "SELECT", Insert = "INSERT", Update = "UPDATE", Delete = "DELETE";
    private static readonly string[] Dml = [Select, Insert, Update, Delete];
    /// <summary>Never for the app: TRUNCATE skips row triggers, TRIGGER and REFERENCES change other people's tables.</summary>
    private static readonly string[] Forbidden = ["TRUNCATE", "TRIGGER", "REFERENCES"];

    /// <summary>Client DB: every table gets full DML, except these (client script 111).</summary>
    private static readonly Dictionary<string, string[]> ClientExceptions = new(StringComparer.Ordinal)
    {
        ["audit.row_change"] = [Select],                    // D15: written only by the SECURITY DEFINER trigger
        ["inventory.stock_movement"] = [Select, Insert],    // D16: append-only
        ["core.daily_rates"] = [Select, Insert],            // D12: add-only
        ["sales.invoice_print"] = [Select, Insert],         // D18: append-only copy count (client script 115)
        ["sales.invoice_refund"] = [Select, Insert],        // D18: append-only refunds of a void (client script 116)
        ["sales.estimate"] = [Select, Insert],              // D19: an estimate never changes (client script 118)
        ["sales.estimate_line"] = [Select, Insert],
        ["sales.estimate_old_gold"] = [Select, Insert],
        ["inventory.stock_count"] = [Select, Insert, Update],   // D20: ended once, never deleted (client script 119)
        ["inventory.stock_count_start"] = [Select, Insert],     // D20: append-only
        ["inventory.stock_count_scan"] = [Select, Insert],
        ["inventory.stock_count_piece"] = [Select, Insert],
        ["cash.movement"] = [Select, Insert],               // D21: append-only (client script 120)
        ["cash.count"] = [Select, Insert],
        ["cash.closing"] = [Select, Insert],
        ["summary.branch_start"] = [Select, Insert],        // D23: append-only (client script 123)
        ["summary.day_summary"] = [Select, Insert],
        ["summary.day_item"] = [Select, Insert],
        ["summary.message_event"] = [Select, Insert],
        ["summary.message"] = [Select, Insert, Update],     // D23: only its state moves
        ["summary.setting"] = [Select, Insert, Update],
        ["ledger.account_entry"] = [Select, Insert],        // D24: append-only (client script 124)
        ["ledger.receipt"] = [Select, Insert],
        ["ledger.receipt_bill"] = [Select, Insert],
        ["ledger.receipt_print"] = [Select, Insert],        // D24: append-only copy count (client script 129)
        ["ledger.receipt_number_series"] = [Select, Insert, Update],
        ["inventory.stock_import"] = [Select, Insert],      // D25: append-only (client script 125)
        ["inventory.tag_label_print"] = [Select, Insert],   // D26: append-only (client script 126)
        ["inventory.tag_label_setting"] = [Select, Insert, Update],
        ["oldgold.lot"] = [Select],                         // D22: written only by SECURITY DEFINER triggers (client script 130)
        ["oldgold.lot_move"] = [Select],
        ["oldgold.lot_check"] = [Select, Insert],           // D22: append-only
        ["oldgold.lot_note"] = [Select, Insert],
        ["oldgold.batch"] = [Select, Insert],               // D22: append-only (client script 131)
        ["oldgold.batch_lot"] = [Select, Insert],
        ["oldgold.batch_result"] = [Select, Insert],
        ["oldgold.lot_use"] = [Select, Insert],
        ["purchase.bill"] = [Select, Insert],               // D27: append-only (client script 132)
        ["purchase.bill_line"] = [Select, Insert],
        ["purchase.bill_cancel"] = [Select, Insert],
        ["purchase.line_close"] = [Select, Insert],
        ["purchase.bill_number_series"] = [Select],         // D27: these two are written only by SECURITY DEFINER triggers
        ["purchase.account_entry"] = [Select],
        ["purchase.payment"] = [Select, Insert],            // D27: append-only (client script 134)
        ["purchase.payment_bill"] = [Select, Insert],
        ["purchase.payment_print"] = [Select, Insert],
        ["purchase.opening"] = [Select, Insert],
        ["purchase.payment_number_series"] = [Select],      // D27: written only by a SECURITY DEFINER trigger
        ["purchase.goods_return"] = [Select, Insert],       // D27: append-only (client script 135)
        ["purchase.goods_return_line"] = [Select, Insert],
        ["purchase.goods_return_print"] = [Select, Insert],
        ["purchase.credit_note"] = [Select, Insert],
        ["purchase.money_back"] = [Select, Insert],
        ["purchase.goods_return_number_series"] = [Select], // D27: these two are written only by SECURITY DEFINER triggers
        ["purchase.money_back_number_series"] = [Select],
        ["public.schemaversions"] = [Select],               // DbUp journal: the pending-scripts check
    };

    /// <summary>Control DB: exactly these tables, exactly these rights (control script 007). Anything else is refused.</summary>
    private static readonly Dictionary<string, string[]> ControlTables = new(StringComparer.Ordinal)
    {
        ["control.client"] = [Select],
        ["control.client_login"] = [Select, Insert, Update],
        ["control.refresh_session"] = Dml,
        ["control.refresh_token"] = [Select, Insert, Update],
        ["control.login_throttle"] = Dml,
        ["core.languages"] = [Select],
        ["core.app_messages"] = [Select],
        ["core.app_message_translations"] = [Select],
        ["public.schemaversions"] = [Select],
    };

    private const string SystemSchemaFilter = "n.nspname NOT IN ('information_schema') AND n.nspname NOT LIKE 'pg\\_%'";

    private sealed record LoginRow(
        string Login, bool Super, bool CreateRole, bool CreateDb, bool Replication, bool BypassRls,
        bool OwnerMember, bool OwnsObjects, bool DbCreate, bool DbTemp, string? MemberOf);

    private sealed record TableRow(
        string Name, bool Select, bool Insert, bool Update, bool Delete, bool Truncate, bool Trigger, bool References);

    private sealed record NamedFlag(string Name, bool Flag);

    /// <summary>Checks the control DB and every client DB listed in it; throws one message listing every problem.</summary>
    /// <param name="logger">Gets what is worth knowing but no reason to stop (see <see cref="CheckClientAsync"/>).</param>
    public static async Task EnsureAsync(ControlDb controlDb, IDbConnectionFactory factory, ILogger logger, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var warnings = new List<string>();
        problems.AddRange(await CheckControlAsync(controlDb.ConnectionString, ct));

        IReadOnlyList<string> clientDbs = [];
        if (problems.Count == 0)
        {
            await using var conn = await controlDb.OpenAsync(ct);
            clientDbs = (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT db_name FROM control.client ORDER BY id", cancellationToken: ct))).AsList();
        }
        foreach (var dbName in clientDbs)
            problems.AddRange(await CheckClientAsync(factory.ConnectionStringFor(dbName), ct, warnings));
        foreach (var warning in warnings) logger.LogWarning("Startup rights check (D17): {Warning}", warning);

        if (problems.Count > 0) throw new InvalidOperationException(Describe(problems));
    }

    public static Task<IReadOnlyList<string>> CheckControlAsync(string appConnectionString, CancellationToken ct = default) =>
        CheckAsync(appConnectionString, client: false, ct, warnings: null);

    /// <summary>
    /// A journal with a script this version doesn't have means the schema is NEWER than the code: a rollback, or a client migrated
    /// before the new version starts. Then a table without an entry here may hold fewer rights than full DML, because a later migration
    /// may have made it append-only; it is told in <paramref name="warnings"/>. This code never touches such a table, and more rights
    /// than DML are refused as always. Without an unknown script nothing is forgiven.
    /// </summary>
    public static Task<IReadOnlyList<string>> CheckClientAsync(
        string appConnectionString, CancellationToken ct = default, ICollection<string>? warnings = null) =>
        CheckAsync(appConnectionString, client: true, ct, warnings);

    public static string Describe(IReadOnlyList<string> problems)
    {
        var sb = new StringBuilder($"The API's database login is not ready (D17). {problems.Count} problem(s):");
        foreach (var p in problems) sb.Append("\n  - ").Append(p);
        sb.Append("\nFix: run `CaratFlow.Api migrate clients` (it migrates the control DB too) with the owner login in ")
          .Append("ConnectionStrings:ControlOwner / ClientTemplateOwner; in docker compose the `migrate` service does this. ")
          .Append($"ConnectionStrings:Control and ClientTemplate must sign in as '{DatabaseLogins.AppRole}' (APP_DB_PASSWORD).");
        return sb.ToString();
    }

    private static async Task<IReadOnlyList<string>> CheckAsync(
        string appConnectionString, bool client, CancellationToken ct, ICollection<string>? warnings)
    {
        var db = new NpgsqlConnectionStringBuilder(appConnectionString).Database ?? "(no database)";
        var problems = new List<string>();
        void Add(string problem) => problems.Add($"{db}: {problem}");

        NpgsqlConnection conn;
        try
        {
            // Unpooled: a startup check should not leave an idle pool behind.
            conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(appConnectionString) { Pooling = false }.ConnectionString);
            await conn.OpenAsync(ct);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            // PostgresException messages carry the SQLSTATE and the login name, never the password or host string.
            Add($"cannot connect as the API login ({ex.Message})");
            return problems;
        }

        await using (conn)
        {
            // 1. Who are we? Owner, member of an owner, or a privileged role = stop here (every right would look granted).
            var login = await conn.QuerySingleAsync<LoginRow>(new CommandDefinition($"""
                SELECT r.rolname AS "Login", r.rolsuper AS "Super", r.rolcreaterole AS "CreateRole", r.rolcreatedb AS "CreateDb",
                       r.rolreplication AS "Replication", r.rolbypassrls AS "BypassRls",
                       pg_has_role(r.oid, d.datdba, 'MEMBER') AS "OwnerMember",
                       EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                               WHERE {SystemSchemaFilter} AND pg_has_role(r.oid, c.relowner, 'MEMBER'))
                       OR EXISTS (SELECT 1 FROM pg_namespace n
                               WHERE {SystemSchemaFilter} AND n.nspname <> 'public' AND pg_has_role(r.oid, n.nspowner, 'MEMBER'))
                           AS "OwnsObjects",
                       has_database_privilege(current_database(), 'CREATE') AS "DbCreate",
                       has_database_privilege(current_database(), 'TEMP') AS "DbTemp",
                       -- Any role it belongs to, directly or not: pg_read_all_data / pg_write_all_data would skip every
                       -- table check below (and read pg_authid); caratflow_app belongs to no role at all.
                       -- (A superuser counts as a member of every role: "is a superuser" already says it all.)
                       CASE WHEN NOT r.rolsuper THEN
                           (SELECT string_agg(b.rolname, ', ' ORDER BY b.rolname) FROM pg_roles b
                            WHERE b.oid <> r.oid AND pg_has_role(r.oid, b.oid, 'MEMBER')) END AS "MemberOf"
                FROM pg_roles r CROSS JOIN pg_database d
                WHERE r.rolname = current_user AND d.datname = current_database()
                """, cancellationToken: ct));

            var identity = new List<string>();
            if (login.Super) identity.Add("is a superuser");
            if (login.CreateRole) identity.Add("may create roles");
            if (login.CreateDb) identity.Add("may create databases");
            if (login.Replication) identity.Add("is a replication role");
            if (login.BypassRls) identity.Add("bypasses row-level security");
            if (login.OwnerMember) identity.Add("owns the database (or is a member of its owner)");
            if (login.OwnsObjects) identity.Add("owns schemas or tables (or is a member of their owner)");
            if (login.MemberOf is { Length: > 0 } roles) identity.Add($"is a member of {roles}");
            if (login.Login == DatabaseLogins.BackupRole)
                identity.Add($"is the backup service's read-only login (BACKUP_DB_PASSWORD), never the API's");
            if (identity.Count > 0)
            {
                Add($"the API login '{login.Login}' {string.Join(", ", identity)}: it must be '{DatabaseLogins.AppRole}', which owns nothing");
                return problems;
            }
            if (login.Login != DatabaseLogins.AppRole)
                Add($"the API login is '{login.Login}', expected '{DatabaseLogins.AppRole}'");
            if (login.DbCreate) Add($"'{login.Login}' has CREATE on the database (may create schemas)");
            if (login.DbTemp) Add($"'{login.Login}' has TEMP on the database");

            // 2. Schemas: never CREATE; USAGE on every schema that holds a table.
            var schemas = await conn.QueryAsync<(string Name, bool Usage, bool Create, bool HasTables)>(new CommandDefinition($"""
                SELECT n.nspname, has_schema_privilege(n.oid, 'USAGE'), has_schema_privilege(n.oid, 'CREATE'),
                       EXISTS (SELECT 1 FROM pg_class c WHERE c.relnamespace = n.oid AND c.relkind IN ('r', 'p'))
                FROM pg_namespace n WHERE {SystemSchemaFilter} ORDER BY n.nspname
                """, cancellationToken: ct));
            foreach (var s in schemas)
            {
                if (s.Create) Add($"schema {s.Name} grants CREATE to the API login");
                if (s.HasTables && !s.Usage) Add($"schema {s.Name} is missing USAGE for {DatabaseLogins.AppRole}");
            }

            // Read here, because the scripts it doesn't know decide how strict step 3 is. Pending ones are named in step 6.
            IReadOnlyList<string> pending = [], unknown = [];
            string? journalProblem = null;
            try
            {
                var journaled = (await conn.QueryAsync<string>(new CommandDefinition(
                    "SELECT scriptname FROM public.schemaversions", cancellationToken: ct))).AsList();
                pending = DatabaseMigrator.PendingScripts(client, journaled);
                if (client) unknown = DatabaseMigrator.UnknownClientScripts(journaled);
            }
            catch (PostgresException ex)
            {
                journalProblem = $"cannot read the migration journal public.schemaversions ({ex.SqlState}: {ex.MessageText})";
            }
            if (unknown.Count > 0)
                warnings?.Add($"{db}: the schema is newer than this version of the API, which does not know {string.Join(", ", unknown)}");

            // 3. Tables: exactly the expected rights.
            var tables = await conn.QueryAsync<TableRow>(new CommandDefinition($"""
                SELECT n.nspname || '.' || c.relname AS "Name",
                       has_table_privilege(c.oid, 'SELECT') AS "Select", has_table_privilege(c.oid, 'INSERT') AS "Insert",
                       has_table_privilege(c.oid, 'UPDATE') AS "Update", has_table_privilege(c.oid, 'DELETE') AS "Delete",
                       has_table_privilege(c.oid, 'TRUNCATE') AS "Truncate", has_table_privilege(c.oid, 'TRIGGER') AS "Trigger",
                       has_table_privilege(c.oid, 'REFERENCES') AS "References"
                FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p') AND {SystemSchemaFilter}
                ORDER BY 1
                """, cancellationToken: ct));
            foreach (var t in tables)
            {
                string[]? expected = client
                    ? ClientExceptions.GetValueOrDefault(t.Name) ?? (t.Name.StartsWith("public.", StringComparison.Ordinal) ? null : Dml)
                    : ControlTables.GetValueOrDefault(t.Name);
                if (expected is null)
                {
                    Add($"table {t.Name} has no grant policy for {DatabaseLogins.AppRole} (add its grants in a new migration and to AppRoleCheck)");
                    continue;
                }
                var held = new Dictionary<string, bool>
                {
                    [Select] = t.Select, [Insert] = t.Insert, [Update] = t.Update, [Delete] = t.Delete,
                    ["TRUNCATE"] = t.Truncate, ["TRIGGER"] = t.Trigger, ["REFERENCES"] = t.References,
                };
                var missing = expected.Where(p => !held[p]).ToList();
                var extra = held.Where(h => h.Value && (Forbidden.Contains(h.Key) || !expected.Contains(h.Key))).Select(h => h.Key).ToList();
                if (missing.Count > 0 && unknown.Count > 0 && !ClientExceptions.ContainsKey(t.Name))
                    warnings?.Add($"{db}: table {t.Name}, unknown to this version, gives {DatabaseLogins.AppRole} no {string.Join(", ", missing)}");
                else if (missing.Count > 0) Add($"table {t.Name} is missing {string.Join(", ", missing)} for {DatabaseLogins.AppRole}");
                if (extra.Count > 0) Add($"table {t.Name} grants {string.Join(", ", extra)} to {DatabaseLogins.AppRole}, which it must not have");
            }

            // 4. Sequences (identity columns): USAGE, so INSERT can take the next id. Not public (DbUp's journal, read only).
            var sequences = await conn.QueryAsync<NamedFlag>(new CommandDefinition($"""
                SELECT n.nspname || '.' || c.relname AS "Name", has_sequence_privilege(c.oid, 'USAGE') AS "Flag"
                FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind = 'S' AND {SystemSchemaFilter} {(client ? "AND n.nspname <> 'public'" : "AND n.nspname = 'control'")}
                ORDER BY 1
                """, cancellationToken: ct));
            foreach (var s in sequences.Where(s => !s.Flag))
                Add($"sequence {s.Name} is missing USAGE for {DatabaseLogins.AppRole}");

            // 5. Routines the app must not run: procedures (attach_*, sync_*) and SECURITY DEFINER functions that are
            //    not triggers (a trigger function cannot be called directly, and triggers fire without an EXECUTE check).
            var routines = await conn.QueryAsync<NamedFlag>(new CommandDefinition($"""
                SELECT n.nspname || '.' || p.proname AS "Name", has_function_privilege(p.oid, 'EXECUTE') AS "Flag"
                FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                WHERE {SystemSchemaFilter} AND n.nspname <> 'public'
                  AND (p.prokind = 'p' OR (p.prosecdef AND p.prorettype <> 'trigger'::regtype))
                ORDER BY 1
                """, cancellationToken: ct));
            foreach (var r in routines.Where(r => r.Flag))
                Add($"routine {r.Name} may be executed by {DatabaseLogins.AppRole}; revoke EXECUTE from PUBLIC");

            // 6. Pending scripts: the API never runs on a schema behind its own code.
            if (journalProblem is not null) Add(journalProblem);
            if (pending.Count > 0) Add($"{pending.Count} migration script(s) not applied: {string.Join(", ", pending)}");
        }
        return problems;
    }
}
