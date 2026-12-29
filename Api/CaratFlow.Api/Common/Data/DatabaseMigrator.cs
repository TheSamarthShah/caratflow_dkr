using System.Reflection;
using DbUp;
using DbUp.Engine;
using DbUp.Support;
using Npgsql;

namespace CaratFlow.Api.Common.Data;

/// <summary>What one migration run did to one database.</summary>
/// <param name="LastScript">Last run-once script in the journal (file name only), or null if none.</param>
/// <param name="ScriptsRun">Run-once scripts applied by this run (seeds not counted).</param>
/// <param name="FailedScript">The script that failed, if any (file name only).</param>
public sealed record MigrationOutcome(
    string Database,
    bool Successful,
    string? LastScript,
    int ScriptsRun,
    string? FailedScript,
    Exception? Error);

/// <summary>
/// DbUp runs for the two kinds of database. Each database keeps its own journal table
/// (<c>public.schemaversions</c>), so control and client scripts never mix.
/// <list type="bullet">
/// <item>Control: <c>Database/Control/Scripts</c> (run once) + <c>Database/Control/Seed</c> (run always).</item>
/// <item>Client: <c>Database/Client/Scripts</c> (run once) + <c>Database/Client/Seed</c> (run always).</item>
/// </list>
/// Embedded resource names use dots for folders. Client scripts keep their pre-split names
/// (<c>CaratFlow.Api.Database.Scripts.001_x.sql</c>) through <c>LogicalName</c> in the csproj, because
/// the journal stores those names. The filters below match on the dotted prefixes.
/// </summary>
public static class DatabaseMigrator
{
    public const string ClientScriptsPrefix = ".Database.Scripts.";
    public const string ClientSeedPrefix = ".Database.Seed.";
    public const string ControlScriptsPrefix = ".Database.Control.Scripts.";
    public const string ControlSeedPrefix = ".Database.Control.Seed.";

    /// <summary>
    /// Key of the session-level advisory lock held while migrating. Advisory locks are per database,
    /// so one constant key serializes runs on the SAME database (API startup vs. the CLI, or two CLI
    /// runs) without blocking other databases. Any fixed bigint works; this is "CFMIGRAT" in ASCII.
    /// </summary>
    private const long MigrationLockKey = 0x43464D4947524154;

    private static readonly Assembly ScriptAssembly = typeof(DatabaseMigrator).Assembly;

    public static void MigrateControl(string connectionString) =>
        ThrowIfFailed(Run(connectionString, ControlScriptsPrefix, ControlSeedPrefix, ensureExists: true));

    /// <param name="ensureExists">Create the database if missing. Only for provisioning and dev/tests.</param>
    public static void MigrateClient(string connectionString, bool ensureExists = false) =>
        ThrowIfFailed(TryMigrateClient(connectionString, ensureExists));

    /// <summary>Like <see cref="MigrateClient"/>, but reports a failure instead of throwing.</summary>
    public static MigrationOutcome TryMigrateClient(string connectionString, bool ensureExists = false) =>
        Run(connectionString, ClientScriptsPrefix, ClientSeedPrefix, ensureExists);

    private static MigrationOutcome Run(string connectionString, string scriptsPrefix, string seedPrefix, bool ensureExists)
    {
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database ?? "";
        try
        {
            if (ensureExists) EnsureDatabase.For.PostgresqlDatabase(connectionString);

            using var lockConnection = OpenLockConnection(connectionString);

            var upgrader = DeployChanges.To
                .PostgresqlDatabase(connectionString)
                .WithScriptsEmbeddedInAssembly(
                    ScriptAssembly,
                    s => s.Contains(scriptsPrefix, StringComparison.Ordinal),
                    new SqlScriptOptions { ScriptType = ScriptType.RunOnce, RunGroupOrder = 1 })
                .WithScriptsEmbeddedInAssembly(
                    ScriptAssembly,
                    s => s.Contains(seedPrefix, StringComparison.Ordinal),
                    new SqlScriptOptions { ScriptType = ScriptType.RunAlways, RunGroupOrder = 2 })
                .WithTransactionPerScript()
                .LogToConsole()
                .Build();

            var result = upgrader.PerformUpgrade();

            var lastScript = upgrader.GetExecutedScripts()
                .Where(s => s.Contains(scriptsPrefix, StringComparison.Ordinal))
                .Select(s => ShortName(s, scriptsPrefix))
                .Order(StringComparer.Ordinal)
                .LastOrDefault();
            var scriptsRun = result.Scripts.Count(s => s.Name.Contains(scriptsPrefix, StringComparison.Ordinal));
            var failedScript = result.ErrorScript is { } es
                ? ShortName(es.Name, es.Name.Contains(scriptsPrefix, StringComparison.Ordinal) ? scriptsPrefix : seedPrefix)
                : null;

            return new MigrationOutcome(database, result.Successful, lastScript, scriptsRun, failedScript, result.Error);
        }
        catch (Exception ex)
        {
            // Cannot connect, cannot create the database, cannot read the journal: still a per-database result.
            return new MigrationOutcome(database, false, null, 0, null, ex);
        }
    }

    /// <summary>
    /// Opens an UNPOOLED connection and takes the migration lock on it; disposing the connection
    /// releases the lock. Unpooled so a session lock can never ride along into a pooled connection.
    /// Waits as long as another run holds the lock (CommandTimeout 0 = no timeout).
    /// </summary>
    private static NpgsqlConnection OpenLockConnection(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        var conn = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            conn.Open();
            using var cmd = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", conn) { CommandTimeout = 0 };
            cmd.Parameters.AddWithValue("key", MigrationLockKey);
            cmd.ExecuteNonQuery();
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Run-once scripts that <paramref name="journaled"/> (the resource names in <c>public.schemaversions</c>)
    /// does not contain yet, as file names. Seeds are left out: they run always and are not journaled.
    /// </summary>
    public static IReadOnlyList<string> PendingScripts(bool client, IEnumerable<string> journaled)
    {
        var prefix = client ? ClientScriptsPrefix : ControlScriptsPrefix;
        var applied = journaled.ToHashSet(StringComparer.Ordinal);
        return ScriptAssembly.GetManifestResourceNames()
            .Where(n => n.Contains(prefix, StringComparison.Ordinal) && !applied.Contains(n))
            .Select(n => ShortName(n, prefix))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Client scripts in <paramref name="journaled"/> that this version doesn't have, as file names: the database was migrated by a
    /// newer version. Control scripts have another prefix, and seeds are not journaled.
    /// </summary>
    public static IReadOnlyList<string> UnknownClientScripts(IEnumerable<string> journaled)
    {
        var known = ScriptAssembly.GetManifestResourceNames().ToHashSet(StringComparer.Ordinal);
        return journaled.Where(n => n.Contains(ClientScriptsPrefix, StringComparison.Ordinal) && !known.Contains(n))
            .Select(n => ShortName(n, ClientScriptsPrefix))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string ShortName(string resourceName, string prefix)
    {
        var i = resourceName.IndexOf(prefix, StringComparison.Ordinal);
        return i < 0 ? resourceName : resourceName[(i + prefix.Length)..];
    }

    private static void ThrowIfFailed(MigrationOutcome outcome)
    {
        if (outcome.Successful) return;
        var where = outcome.FailedScript is null ? "" : $" at script '{outcome.FailedScript}'";
        throw new InvalidOperationException(
            $"Database migration failed for '{outcome.Database}'{where}.", outcome.Error);
    }
}
