using System.Diagnostics;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using Dapper;

namespace CaratFlow.Api.Core.Clients;

/// <summary>One row of <c>control.client</c> as the migration runner needs it.</summary>
public sealed record ClientDbRow(long Id, string Code, string DbName);

/// <summary>The result of migrating one client database.</summary>
public sealed record ClientMigrationResult(
    string ClientCode,
    string DbName,
    bool Ok,
    string? SchemaVersion,
    int ScriptsRun,
    TimeSpan Duration,
    string? Error);

/// <summary>
/// Migrates client databases one after another. A failure is recorded and reported, and the
/// next client is still migrated: one broken client must not hold back all the others.
/// After each client, writes its schema version and status to <c>control.client</c>.
/// Used by API startup, <c>migrate clients</c> and <c>client create</c>.
/// </summary>
public sealed class ClientMigrationRunner(ControlDb controlDb, IDbConnectionFactory factory, TimeProvider clock)
{
    /// <summary>Errors are stored in the control DB and printed; keep them to a readable size.</summary>
    private const int MaxErrorLength = 2000;

    /// <summary>Every client (suspended ones too, so they stay migrated), or only <paramref name="code"/>.</summary>
    public async Task<IReadOnlyList<ClientDbRow>> ListClientsAsync(string? code = null, CancellationToken ct = default)
    {
        await using var conn = await controlDb.OpenAsync(ct);
        var rows = await conn.QueryAsync<ClientDbRow>(new CommandDefinition("""
            SELECT id, code, db_name
            FROM control.client
            WHERE @Code::text IS NULL OR code = @Code
            ORDER BY id
            """, new { Code = code?.ToUpperInvariant() }, cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<IReadOnlyList<ClientMigrationResult>> MigrateAsync(
        IEnumerable<ClientDbRow> clients, CancellationToken ct = default)
    {
        var results = new List<ClientMigrationResult>();
        foreach (var client in clients)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await MigrateOneAsync(client, ensureExists: false, ct));
        }
        return results;
    }

    /// <param name="ensureExists">Create the database first if missing (provisioning only).</param>
    public async Task<ClientMigrationResult> MigrateOneAsync(ClientDbRow client, bool ensureExists, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        // DbUp is synchronous; Task.Run keeps a long migration off the caller's thread.
        var outcome = await Task.Run(
            () => DatabaseMigrator.TryMigrateClient(factory.ConnectionStringFor(client.DbName), ensureExists), ct);
        watch.Stop();

        var error = outcome.Successful ? null : Describe(outcome);
        try
        {
            await RecordAsync(client.Id, outcome.LastScript, outcome.Successful, error, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The client DB may be fine, but its control row is now stale: report this client as failed.
            error = Truncate($"{error}{(error is null ? "" : " | ")}Could not record schema version: {ex.Message}");
            return new ClientMigrationResult(client.Code, client.DbName, false, outcome.LastScript, outcome.ScriptsRun, watch.Elapsed, error);
        }

        return new ClientMigrationResult(
            client.Code, client.DbName, outcome.Successful, outcome.LastScript, outcome.ScriptsRun, watch.Elapsed, error);
    }

    /// <summary>
    /// A FAILED run keeps the last script that DID apply (the journal is the truth), so
    /// <c>schema_version</c> never claims a script that did not run.
    /// </summary>
    private async Task RecordAsync(long clientId, string? lastScript, bool ok, string? error, CancellationToken ct)
    {
        await using var conn = await controlDb.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE control.client
            SET schema_version        = COALESCE(@LastScript, schema_version),
                migrated_at           = @Now,
                last_migration_status = @Status,
                last_migration_error  = @Error
            WHERE id = @Id
            """,
            new { Id = clientId, LastScript = lastScript, Now = clock.GetUtcNow(), Status = ok ? "OK" : "FAILED", Error = error },
            cancellationToken: ct));
    }

    private static string Describe(MigrationOutcome outcome)
    {
        // PostgresException.Message already carries the SQLSTATE, e.g. "42P07: relation ... already exists".
        var message = outcome.Error?.Message ?? "Migration failed.";
        return Truncate(outcome.FailedScript is null ? message : $"{outcome.FailedScript}: {message}");
    }

    private static string Truncate(string s) => s.Length <= MaxErrorLength ? s : s[..MaxErrorLength];
}
