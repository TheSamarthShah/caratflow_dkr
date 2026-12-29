using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Inventory.Tags;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>
/// What the shop owed a supplier before CaratFlow, or had paid them ahead (D27): one valid balance per supplier, by OWNER or ADMIN, taken
/// back by an opposite row. The database keeps these rules (migration 134); here the messages are made. Safe to send again by its key.
/// </summary>
[Scoped]
public sealed class SupplierOpeningService(PurchaseService purchases, TransactionRunner transactions, IClientDb db, IClientContext context, TimeProvider clock)
{
    public async Task<SupplierAccount> SaveAsync(long supplierId, SupplierOpeningRequest r, CancellationToken ct)
    {
        var today = clock.TodayIst();
        var errors = new FieldErrors();
        var key = SupplierPaymentService.Key(r.SaveKey, errors);
        var note = FieldErrors.Clean(r.Note);
        if (r.WeOwe is null) errors.Add(MessageCodes.FieldRequired, "weOwe");
        if (r.Amount is null) errors.Add(MessageCodes.FieldRequired, "amount");
        else if (r.Amount <= 0) errors.Add(MessageCodes.ValueMustBePositive, "amount");
        else errors.Decimal("amount", r.Amount, 14, 2);
        if (r.StoodOn is not { } stoodOn) errors.Add(MessageCodes.FieldRequired, "stoodOn");
        else if (stoodOn > today) errors.Add(MessageCodes.PurchaseDateFuture, "stoodOn");
        else if (stoodOn < today.AddYears(-30)) errors.Add(MessageCodes.ValidationError, "stoodOn");
        else if (r.PayBy < stoodOn) errors.Add(MessageCodes.DateRangeInvalid, "payBy");
        if (r is { WeOwe: false, PayBy: not null }) errors.Add(MessageCodes.ValidationError, "payBy"); // an advance is not paid again
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();
        var amount = r.WeOwe == true ? r.Amount!.Value : -r.Amount!.Value;

        return await WriteAsync(supplierId, key, """
            INSERT INTO purchase.opening (supplier_id, branch_id, save_key, business_day, stood_on, pay_by, amount, note)
            VALUES (@supplierId, @Branch, @key, @today, @StoodOn, @PayBy, @amount, @note)
            """, new { supplierId, Branch = context.BranchId, key, today, r.StoodOn, r.PayBy, amount, note }, ct);
    }

    /// <summary>Takes the valid balance back. Which one that is, is read here; the unique index stops a second person doing the same.</summary>
    public async Task<SupplierAccount> CorrectAsync(long supplierId, SupplierCorrectRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = SupplierPaymentService.Key(r.SaveKey, errors);
        var note = FieldErrors.Clean(r.Note);
        errors.Required("note", note);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();

        long? valid;
        await using (var conn = await db.OpenAsync(ct))
        {
            valid = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
                SELECT o.id FROM purchase.opening o
                WHERE o.supplier_id = @supplierId AND o.corrects_id IS NULL AND NOT EXISTS (SELECT 1 FROM purchase.opening c WHERE c.corrects_id = o.id)
                """, new { supplierId }, cancellationToken: ct));
        }
        if (valid is null)
        {
            if (await IsStoredAsync(supplierId, key, ct)) return await purchases.AccountAsync(supplierId, ct);
            AppErrors.Conflict(MessageCodes.SupplierAlreadyCorrected);
        }
        // Amount and day are placeholders: the guard replaces them by the first row's.
        return await WriteAsync(supplierId, key, """
            INSERT INTO purchase.opening (supplier_id, branch_id, save_key, business_day, stood_on, amount, note, corrects_id)
            VALUES (@supplierId, @Branch, @key, @today, @today, 1, @note, @valid)
            """, new { supplierId, Branch = context.BranchId, key, today = clock.TodayIst(), note, valid }, ct);
    }

    private async Task<SupplierAccount> WriteAsync(long supplierId, Guid key, string sql, object parameters, CancellationToken ct)
    {
        if (await IsStoredAsync(supplierId, key, ct)) return await purchases.AccountAsync(supplierId, ct);
        await using (var conn = await db.OpenAsync(ct))
        {
            // Not this branch's party, or none: nothing is told about it (D2). Inactive: the guard says so.
            if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS (SELECT 1 FROM core.parties WHERE id = @supplierId AND (branch_id IS NULL OR branch_id = @Branch))",
                    new { supplierId, Branch = context.BranchId }, cancellationToken: ct)))
                AppErrors.NotFound(MessageCodes.SupplierNotFound, new { Id = supplierId });
        }
        try
        {
            await transactions.ExecuteAsync((scope, token) => scope.Connection.ExecuteAsync(
                new CommandDefinition(sql, parameters, scope.Transaction, cancellationToken: token)), ct);
        }
        catch (PostgresException)
        {
            if (!await IsStoredAsync(supplierId, key, ct)) throw; // else the twin of this save was first
        }
        return await purchases.AccountAsync(supplierId, ct);
    }

    private async Task<bool> IsStoredAsync(long supplierId, Guid key, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM purchase.opening WHERE save_key = @key AND supplier_id = @supplierId)", new { key, supplierId }, cancellationToken: ct));
    }
}
