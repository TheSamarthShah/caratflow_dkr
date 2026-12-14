using CaratFlow.Api.Common.DI;
using Npgsql;

namespace CaratFlow.Api.Common.Data;

[Scoped]
public sealed class TransactionRunner(NpgsqlDataSource dataSource)
{
    public async Task ExecuteAsync(
        Func<NpgsqlTransaction, CancellationToken, Task> work,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await work(tx, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<T> ExecuteAsync<T>(
        Func<NpgsqlTransaction, CancellationToken, Task<T>> work,
        CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var result = await work(tx, ct);
        await tx.CommitAsync(ct);

        return result;
    }
}