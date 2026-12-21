using System.Globalization;
using CaratFlow.Api.Common.DI;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Common.Clients;

/// <summary>
/// The current request's client database. The ONLY way feature code reaches client data:
/// the database comes from <see cref="IClientContext"/> (JWT claims), never from a parameter.
/// </summary>
public interface IClientDb
{
    /// <summary>Opens a connection for reads. The caller disposes it.</summary>
    ValueTask<NpgsqlConnection> OpenAsync(CancellationToken ct = default);

    /// <summary>
    /// Opens a connection, begins a transaction and, as its first statement, sets the acting user and
    /// branch for the audit trigger (D3). All writes go through this. The caller disposes the scope;
    /// without <see cref="ClientWriteScope.CommitAsync"/> it rolls back.
    /// </summary>
    Task<ClientWriteScope> BeginWriteAsync(CancellationToken ct = default);
}

public static class ClientDbReads
{
    /// <summary>
    /// Runs a read inside <paramref name="scope"/>'s transaction, or on its own connection when there is none. A read
    /// inside a write MUST pass the scope: a second connection would not see this transaction's own changes, and taking
    /// one while holding locks can empty the pool (every request waits for a connection another one holds).
    /// </summary>
    public static async Task<T> ReadAsync<T>(
        this IClientDb db, ClientWriteScope? scope, Func<NpgsqlConnection, NpgsqlTransaction?, Task<T>> read, CancellationToken ct)
    {
        if (scope is not null) return await read(scope.Connection, scope.Transaction);

        await using var conn = await db.OpenAsync(ct);
        return await read(conn, null);
    }
}

[Scoped]
public sealed class ClientDb(IClientContext context, IDbConnectionFactory factory) : IClientDb
{
    public async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var client = await context.GetClientAsync(ct);
        return await factory.DataSourceFor(client.DbName).OpenConnectionAsync(ct);
    }

    public async Task<ClientWriteScope> BeginWriteAsync(CancellationToken ct = default)
    {
        var conn = await OpenAsync(ct);
        try
        {
            var tx = await conn.BeginTransactionAsync(ct);
            await SetSessionContextAsync(tx, context.UserId, context.BranchId, ct);
            return new ClientWriteScope(conn, tx);
        }
        catch
        {
            // Disposing an open connection with an open transaction rolls it back and returns it to the pool.
            await conn.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// <c>set_config(name, value, is_local := true)</c> is the function form of <c>SET LOCAL</c>:
    /// the value lives only until this transaction commits or rolls back, so a pooled connection
    /// handed to the next request starts clean (D3). It takes parameters, unlike <c>SET</c>, so no
    /// value is ever interpolated into SQL. The audit trigger reads <c>app.current_user_id</c>.
    /// </summary>
    internal static Task SetSessionContextAsync(NpgsqlTransaction tx, string userId, long branchId, CancellationToken ct)
    {
        const string sql = """
            SELECT set_config('app.current_user_id', @Uid, true),
                   set_config('app.current_branch_id', @Bid, true)
            """;
        return tx.Connection!.ExecuteAsync(new CommandDefinition(
            sql,
            new { Uid = userId, Bid = branchId.ToString(CultureInfo.InvariantCulture) },
            transaction: tx,
            cancellationToken: ct));
    }
}

/// <summary>
/// One write transaction on the client database, already carrying the acting user and branch.
/// Owns both the connection and the transaction so the connection goes back to the pool on dispose.
/// Its constructor is internal: only <see cref="ClientDb"/> can make one, so no write can skip the hook.
/// </summary>
public sealed class ClientWriteScope : IAsyncDisposable
{
    internal ClientWriteScope(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        Connection = connection;
        Transaction = transaction;
    }

    public NpgsqlConnection Connection { get; }
    public NpgsqlTransaction Transaction { get; }

    public Task CommitAsync(CancellationToken ct = default) => Transaction.CommitAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await Transaction.DisposeAsync(); // rolls back if not committed
        await Connection.DisposeAsync();  // returns the connection to the pool
    }
}
