using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.DI;

namespace CaratFlow.Api.Common.Data;

/// <summary>
/// Runs several repository saves in ONE client-database transaction. The scope handed to
/// <c>work</c> already carries the acting user and branch (see <see cref="IClientDb.BeginWriteAsync"/>);
/// pass it to each <c>SaveAsync(changes, scope)</c>. Commits only if <c>work</c> completes.
/// </summary>
[Scoped]
public sealed class TransactionRunner(IClientDb db)
{
    public async Task ExecuteAsync(
        Func<ClientWriteScope, CancellationToken, Task> work,
        CancellationToken ct = default)
    {
        await using var scope = await db.BeginWriteAsync(ct);

        await work(scope, ct);
        await scope.CommitAsync(ct);
    }

    public async Task<T> ExecuteAsync<T>(
        Func<ClientWriteScope, CancellationToken, Task<T>> work,
        CancellationToken ct = default)
    {
        await using var scope = await db.BeginWriteAsync(ct);

        var result = await work(scope, ct);
        await scope.CommitAsync(ct);

        return result;
    }
}
