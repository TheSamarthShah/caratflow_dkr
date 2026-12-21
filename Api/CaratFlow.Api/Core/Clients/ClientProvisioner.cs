using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Auth;
using Dapper;

namespace CaratFlow.Api.Core.Clients;

public sealed record CreateClientRequest(string Code, string Name, string OwnerLogin, string OwnerPassword, string StateCode);

/// <param name="ClientId">0 when the migration failed (no control row written).</param>
/// <param name="LoginCreated">False when the owner login already existed (its password is left unchanged).</param>
/// <param name="StateSet">False when the client already existed: its branch may have bills, so the state is left unchanged.</param>
public sealed record CreateClientResult(
    long ClientId,
    string Code,
    string DbName,
    ClientMigrationResult Migration,
    bool LoginCreated,
    bool StateSet);

/// <summary>
/// Creates a client: its database, schema and seed data, an owner user, the control row and the
/// owner's login. Every step is idempotent, so a run that stopped half-way is finished by running
/// the same command again. Nothing is ever rolled back by dropping a database: an automatic
/// <c>DROP DATABASE</c> in a tool is one bad argument away from deleting a real client.
/// <para>
/// The control row (which makes the client able to log in) is written LAST, together with the
/// owner login in one transaction, so a half-provisioned client can never be logged in to.
/// </para>
/// </summary>
public sealed partial class ClientProvisioner(
    ControlDb controlDb, IDbConnectionFactory factory, ClientMigrationRunner runner)
{
    public const int MinPasswordLength = 8;

    /// <summary>The branch the core seed creates.</summary>
    public const string MainBranch = "MAIN";

    /// <summary>The owner: everything an ADMIN can do, plus voiding posted documents (D6).</summary>
    public const string OwnerRole = Roles.Owner;

    // [GeneratedRegex] (.NET 7+) builds the matcher at compile time: no runtime regex parsing,
    // and the pattern is checked by the compiler. "partial" lets the generator supply the body.
    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,29}$")]
    private static partial Regex CodePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,59}$")]
    private static partial Regex LoginPattern();

    /// <summary>
    /// The database name is derived from the code, never typed: <c>cf_</c> + lower-case code. The code
    /// pattern allows only <c>[A-Z0-9_]</c>, so the name is always a plain PostgreSQL identifier.
    /// </summary>
    public static string DbNameFor(string code) => "cf_" + code.ToLowerInvariant();

    /// <summary>Throws <see cref="ArgumentException"/> for bad input, before anything is created.</summary>
    public static CreateClientRequest Normalize(CreateClientRequest request)
    {
        var code = (request.Code ?? "").Trim().ToUpperInvariant();
        var name = (request.Name ?? "").Trim();
        var login = (request.OwnerLogin ?? "").Trim().ToLowerInvariant();

        if (!CodePattern().IsMatch(code))
            throw new ArgumentException("Client code: 2-30 characters, A-Z, 0-9 or _, starting with a letter.");
        if (name.Length is 0 or > 200)
            throw new ArgumentException("Client name: 1-200 characters.");
        if (!LoginPattern().IsMatch(login))
            throw new ArgumentException("Owner login: 3-60 characters, a-z, 0-9, '.', '_' or '-'.");
        if ((request.OwnerPassword ?? "").Length < MinPasswordLength)
            throw new ArgumentException($"Owner password: at least {MinPasswordLength} characters.");

        return new CreateClientRequest(code, name, login, request.OwnerPassword!, NormalizeState(request.StateCode));
    }

    /// <summary>The same rule as a party's state. Throws <see cref="ArgumentException"/>.</summary>
    public static string NormalizeState(string? stateCode)
    {
        var state = (stateCode ?? "").Trim();
        return StateCodes.IsValid(state) ? state : throw new ArgumentException("State code: the 2-digit GST state code, e.g. 24 for Gujarat.");
    }

    public async Task<CreateClientResult> CreateAsync(CreateClientRequest request, CancellationToken ct = default)
    {
        request = Normalize(request);

        // A re-run keeps the database the client already has.
        var existing = (await runner.ListClientsAsync(request.Code, ct)).SingleOrDefault();
        var dbName = existing?.DbName ?? DbNameFor(request.Code);
        if (existing is null) await EnsureDbNameFreeAsync(dbName, ct);

        // 1-3. CREATE DATABASE (if missing), client scripts, seeds.
        var migration = await runner.MigrateOneAsync(
            existing ?? new ClientDbRow(0, request.Code, dbName), ensureExists: true, ct);
        if (!migration.Ok) return new CreateClientResult(existing?.Id ?? 0, request.Code, dbName, migration, false, false);

        // 4. The owner as a user of the client database, and the shop's GST state.
        await PrepareClientAsync(dbName, request, setState: existing is null, ct);

        // 5. Control row + owner login, in one transaction.
        var (clientId, loginCreated) = await RegisterAsync(request, dbName, migration, ct);
        return new CreateClientResult(clientId, request.Code, dbName, migration, loginCreated, StateSet: existing is null);
    }

    private async Task EnsureDbNameFreeAsync(string dbName, CancellationToken ct)
    {
        await using var conn = await controlDb.OpenAsync(ct);
        var taken = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM control.client WHERE db_name = @DbName)",
            new { DbName = dbName }, cancellationToken: ct));
        if (taken) throw new ArgumentException($"Database '{dbName}' already belongs to another client.");
    }

    private async Task PrepareClientAsync(string dbName, CreateClientRequest request, bool setState, CancellationToken ct)
    {
        await using var conn = await factory.DataSourceFor(dbName).OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var branchId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT id FROM core.branches WHERE is_default ORDER BY id LIMIT 1", transaction: tx, cancellationToken: ct))
            ?? throw new InvalidOperationException($"No default branch in '{dbName}': the core seed did not run.");

        // Same transaction-local session context as every other write (D3). created_by REFERENCES
        // core.users(id) and the owner is the first user, so the owner is recorded as creating their own
        // row: the FK is checked after the row is inserted, so the self-reference is valid.
        await ClientDb.SetSessionContextAsync(tx, request.OwnerLogin, branchId, ct);

        // No conflict target: an existing row with the same id OR username is left alone.
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO core.users (id, branch_id, username, full_name, role)
            VALUES (@UserId, @BranchId, @UserId, @FullName, @Role)
            ON CONFLICT DO NOTHING
            """,
            new { UserId = request.OwnerLogin, BranchId = branchId, FullName = request.Name, Role = OwnerRole },
            transaction: tx, cancellationToken: ct));

        // The seed's state (24) is only a placeholder. No control row yet = nobody could sign in, so no bill exists.
        if (setState)
        {
            var updated = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE core.branches SET state_code = @StateCode WHERE code = @MainBranch",
                new { request.StateCode, MainBranch }, transaction: tx, cancellationToken: ct));
            if (updated != 1) throw new InvalidOperationException($"No {MainBranch} branch in '{dbName}': the core seed did not run.");
        }

        await tx.CommitAsync(ct);
    }

    private async Task<(long ClientId, bool LoginCreated)> RegisterAsync(
        CreateClientRequest request, string dbName, ClientMigrationResult migration, CancellationToken ct)
    {
        await using var conn = await controlDb.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var clientId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO control.client (code, name, db_name, schema_version, migrated_at, last_migration_status)
            VALUES (@Code, @Name, @DbName, @SchemaVersion, NOW(), 'OK')
            ON CONFLICT (code) DO NOTHING
            RETURNING id
            """,
            new { request.Code, request.Name, DbName = dbName, migration.SchemaVersion },
            transaction: tx, cancellationToken: ct))
            ?? await conn.ExecuteScalarAsync<long>(new CommandDefinition(
                "SELECT id FROM control.client WHERE code = @Code", new { request.Code },
                transaction: tx, cancellationToken: ct));

        // An existing login keeps its password: re-running create must never reset an owner's password.
        var inserted = await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO control.client_login (client_id, login_name, user_id, password_hash)
            VALUES (@ClientId, @Login, @Login, @Hash)
            ON CONFLICT DO NOTHING
            """,
            new { ClientId = clientId, Login = request.OwnerLogin, Hash = LoginService.HashPassword(request.OwnerPassword) },
            transaction: tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return (clientId, inserted == 1);
    }
}
