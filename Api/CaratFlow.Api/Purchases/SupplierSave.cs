using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>The supplier's documents that carry a save key: the only names <see cref="SupplierSave"/> puts into SQL.</summary>
public enum SupplierDocument { Payment, GoodsReturn, MoneyBack }

/// <summary>
/// One way to save a payment, a return and money back (D27): safe to send again, and with the locks in one order: branch (shared) →
/// supplier → what the document itself needs (tags by id, bill lines by id) → number series.
/// </summary>
[Scoped]
public sealed class SupplierSave(InvoicePricer pricer, TransactionRunner transactions, IClientDb db, IClientContext context, TimeProvider clock)
{
    /// <param name="Different">The stored document is not what was sent now.</param>
    public sealed record Answer<T>(T Document, bool AlreadySaved, bool Different);

    private sealed record Found(long Id, long BranchId);

    /// <summary>All zeros is what a broken client sends; as a key it would make every such document "the same".</summary>
    public static Guid Key(Guid? key, FieldErrors errors)
    {
        if (key is null || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "saveKey");
        return key ?? Guid.Empty;
    }

    /// <summary>
    /// The key is looked up first, before any check, because a repeat of a save that did arrive must answer it even if the bill is paid
    /// or the piece is gone by now. <paramref name="write"/> looks again under the supplier's lock (<see cref="ExistsAsync"/>) and
    /// answers null when the twin was first; the unique index is the last stop.
    /// </summary>
    public async Task<Answer<T>> RunAsync<T>(
        SupplierDocument kind, Guid key, Func<long, Task<T>> read, Func<T, bool> isSame,
        Func<BillingBranch, DateOnly, ClientWriteScope, CancellationToken, Task<long?>> write, CancellationToken ct)
    {
        if (await StoredAsync() is { } stored) return stored;
        try
        {
            var id = await transactions.ExecuteAsync(async (scope, token) =>
            {
                var branch = await pricer.BranchAsync(scope, token); // FOR SHARE: a count of the drawer waits for us, or we for it
                return await write(branch, clock.TodayIst(), scope, token); // the clock is read once, after that wait
            }, ct);
            if (id is { } written) return new Answer<T>(await read(written), AlreadySaved: false, Different: false);
        }
        catch (Exception ex) when (ex is PostgresException or AppException)
        {
            // The same save at the same moment: this one failed on what the first one stored, and the key is there now.
            if (await StoredAsync() is { } first) return first;
            throw;
        }
        return await StoredAsync() ?? throw new AppException(MessageCodes.ConcurrencyConflict, StatusCodes.Status409Conflict);

        async Task<Answer<T>?> StoredAsync()
        {
            Found? found;
            await using (var conn = await db.OpenAsync(ct)) found = await FindAsync(kind, key, conn, null, ct);
            if (found is null) return null;
            if (found.BranchId != context.BranchId) AppErrors.Conflict(MessageCodes.SupplierKeyOtherBranch);
            var document = await read(found.Id);
            return new Answer<T>(document, AlreadySaved: true, Different: !isSame(document));
        }
    }

    public static async Task<bool> ExistsAsync(SupplierDocument kind, Guid key, ClientWriteScope scope, CancellationToken ct) =>
        await FindAsync(kind, key, scope.Connection, scope.Transaction, ct) is not null;

    private static Task<Found?> FindAsync(SupplierDocument kind, Guid key, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<Found>(new CommandDefinition(
            $"""SELECT id AS "Id", branch_id AS "BranchId" FROM {Table(kind)} WHERE save_key = @key""", new { key }, tx, cancellationToken: ct));

    private static string Table(SupplierDocument kind) => kind switch
    {
        SupplierDocument.Payment => "purchase.payment",
        SupplierDocument.GoodsReturn => "purchase.goods_return",
        _ => "purchase.money_back",
    };

    /// <summary>An active supplier of this branch, locked (FOR NO KEY UPDATE): their bills, cancels, payments and returns wait here.</summary>
    /// <returns>Whether they have a GSTIN.</returns>
    public async Task<bool> LockSupplierAsync(long supplierId, ClientWriteScope scope, CancellationToken ct)
    {
        var party = await scope.Connection.QuerySingleOrDefaultAsync<(long? BranchId, bool Active, bool Supplier, string? Gstin)?>(new CommandDefinition(
            "SELECT branch_id, is_active, is_supplier, gstin FROM core.parties WHERE id = @supplierId FOR NO KEY UPDATE", new { supplierId }, scope.Transaction, cancellationToken: ct));
        if (party is not { } p || (p.BranchId is { } owner && owner != context.BranchId)) { AppErrors.Validation(MessageCodes.SupplierNotFound, "supplierId"); return false; }
        if (!p.Active || !p.Supplier) AppErrors.Conflict(MessageCodes.SupplierInactive);
        return !string.IsNullOrWhiteSpace(p.Gstin);
    }

    /// <summary>For a document that takes another one back: it must be this branch's own.</summary>
    public async Task EnsureOwnAsync(SupplierDocument kind, long id, ClientWriteScope scope, CancellationToken ct)
    {
        if (!await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                $"SELECT EXISTS (SELECT 1 FROM {Table(kind)} WHERE id = @id AND branch_id = @Branch)", new { id, Branch = context.BranchId }, scope.Transaction, cancellationToken: ct)))
            AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
    }
}
