using System.Globalization;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Ledger;
using CaratFlow.Api.Sales.Billing;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// Voids a POSTED bill of this branch (D6, D18 "Void"), in ONE transaction: the bill stays, marked VOID with who, when and
/// why; the money handed back is recorded; its pieces return to stock. The number stays used. There is no edit and no undo.
/// <para>
/// ORDER, as the database needs it: lock the bill (FOR UPDATE, the lock post and print take, so a void and a print queue)
/// → the customer's row, when the bill has a rest on udhaar (D24; before the tags, as in a post) → status VOID (the D6 guard checks the role and sets who and when) → refund rows (allowed only under a bill this
/// transaction voided) → tags by ascending id (allowed only while their latest sale is a VOID bill). The check at COMMIT
/// (CFV07) then proves the refunds add up and every piece came back.
/// </para>
/// Not <c>documents.void</c> and not <see cref="DocumentRepository{TEntity}"/>: that path knows nothing of refunds or tags.
/// </summary>
[Scoped]
public sealed class InvoiceVoidService(
    InvoiceRepository invoices, TransactionRunner transactions, IClientDb db, IClientContext context, TimeProvider clock)
{
    private const int MaxReason = 500;
    private const int MaxRefunds = 20;
    private const string HuidIndex = "ux_tag_huid_in_stock";
    private static readonly CultureInfo India = CultureInfo.GetCultureInfo("en-IN");

    public async Task<VoidInvoiceResponse> VoidAsync(long id, VoidInvoiceRequest request, CancellationToken ct)
    {
        var (rowVersion, reason, refunds, oldGold) = Validate(request);
        // The Indian calendar day the money goes back, read ONCE (also at 20:00 UTC: that is already tomorrow in India).
        var today = clock.TodayIst();

        bool alreadyVoided;
        try
        {
            alreadyVoided = await transactions.ExecuteAsync(
                (scope, token) => VoidAsync(id, rowVersion, reason, refunds, oldGold, today, scope, token), ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && ex.ConstraintName == HuidIndex)
        {
            // Another void or tag save put the same HUID on an IN_STOCK tag after our check (step 3). Our transaction is
            // rolled back, so nothing changed; name the clash, read on a new connection now that the other one committed.
            await using var conn = await db.OpenAsync(ct);
            await RefuseHuidClashAsync(id, conn, null, ct);
            // The other HUID is gone again (its save rolled back): nothing to name; the void can simply be sent again.
            throw new AppException(MessageCodes.ConcurrencyConflict, StatusCodes.Status409Conflict, innerException: ex);
        }

        var bill = (await invoices.GetStoredAsync(id, context.BranchId, today, ct))!; // a void bill is never deleted
        return new VoidInvoiceResponse(bill, alreadyVoided);
    }

    /// <returns>True when the bill was already voided with exactly this request (nothing is written then).</returns>
    private async Task<bool> VoidAsync(
        long id, int rowVersion, string reason, IReadOnlyList<BillPayment> refunds, bool oldGold, DateOnly today,
        ClientWriteScope scope, CancellationToken ct)
    {
        // 1. The bill row. A second void of the same bill waits here, then sees VOID. Another branch's bill reads as missing.
        var stored = await InvoiceRepository.LockAsync(id, context.BranchId, scope, ct);
        if (stored is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });

        // 2. Already VOID: a repeat after a lost answer, or someone else was first. Before the version check, as in post:
        //    the repeat still carries the old version.
        if (stored.Status == DocumentStatus.Void)
        {
            var bill = (await InvoiceRepository.ReadStoredAsync(id, context.BranchId, today, scope.Connection, scope.Transaction, ct))!;
            if (IsOurs(bill.Void!, reason, refunds, oldGold)) return true;
            // Not ours: the money may already have gone back. Never a success, never a second refund.
            AppErrors.Conflict(MessageCodes.InvoiceAlreadyVoided, new
            {
                by = bill.Void!.VoidedBy,
                at = TimeZoneInfo.ConvertTime(bill.Void.VoidedAt, IndiaZone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
                refunds = RefundsText(bill.Void.Refunds),
            });
        }
        if (stored.Status != DocumentStatus.Posted) AppErrors.Conflict(MessageCodes.InvoiceVoidNotPosted, new { Key = id });
        if (stored.RowVersion != rowVersion) AppErrors.Conflict(MessageCodes.ConcurrencyConflict, new { Key = id });

        var posted = (await InvoiceRepository.ReadStoredAsync(id, context.BranchId, today, scope.Connection, scope.Transaction, ct))!;

        // 3. What the cashier must get right. The refunds add up to what was paid, to the paisa (any modes); old gold goes
        //    back to the customer. A returning HUID must not be on another IN_STOCK piece (a new tag may carry it by now).
        var errors = new List<AppErrorDetail>();
        var refunded = refunds.Sum(r => r.Amount);
        if (refunded != posted.Totals.PaidTotal)
            errors.Add(AppErrors.Detail(MessageCodes.VoidRefundMismatch, "refunds", new { paid = posted.Totals.PaidTotal, refunded }));
        if (posted.Totals.OldGoldTotal > 0 && !oldGold)
            errors.Add(AppErrors.Detail(MessageCodes.VoidOldGoldNotConfirmed, "oldGoldReturned", new { amount = posted.Totals.OldGoldTotal }));
        if (errors.Count > 0) AppErrors.ValidationMany(errors);
        await RefuseHuidClashAsync(id, scope.Connection, scope.Transaction, ct);

        // A bill with a rest on udhaar: the customer's row, so a receipt for this bill is either before the void (its money
        // becomes credit) or after it (it finds the bill gone). The refunds stay what was paid at the counter (116).
        var onAccount = posted.Totals.PaidTotal < posted.Totals.NetPayable;
        if (onAccount) await AccountRepository.LockPartyAsync(posted.PartyId!.Value, scope, ct);

        // 4. The void itself. The guard (116) refuses a role that may not void, and sets voided_at / voided_by.
        //    void_old_gold_returned stays NULL when the bill took no old gold: there was nothing to hand back.
        await scope.Connection.ExecuteAsync(new CommandDefinition("""
            UPDATE sales.invoice SET status = 'VOID', void_reason = @Reason, void_old_gold_returned = @OldGold
            WHERE id = @Id AND status = 'POSTED'
            """, new { Id = id, Reason = reason, OldGold = posted.Totals.OldGoldTotal > 0 ? true : (bool?)null },
            scope.Transaction, cancellationToken: ct));

        if (onAccount) await AccountService.TakeBillBackAsync(id, posted.PartyId!.Value, context.BranchId, today, scope, ct);

        // 5. The money handed back, dated today (IST).
        for (var i = 0; i < refunds.Count; i++)
        {
            await scope.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO sales.invoice_refund (invoice_id, line_no, mode, amount, reference, refunded_on)
                VALUES (@Id, @LineNo, @Mode, @Amount, @Reference, @Day)
                """, new { Id = id, LineNo = (short)(i + 1), refunds[i].Mode, refunds[i].Amount, refunds[i].Reference, Day = today },
                scope.Transaction, cancellationToken: ct));
        }

        // 6. The pieces, in ascending id order (the order every claim takes, so a void and a post can't deadlock). Each
        //    gets its SALE_VOID movement with its weights as they are, in the same transaction (D16).
        foreach (var tagId in posted.Lines.Select(l => l.TagId).Order())
        {
            var tag = await scope.Connection.QuerySingleOrDefaultAsync<ReturnedTag>(new CommandDefinition("""
                UPDATE inventory.tag SET status = 'IN_STOCK' WHERE id = @Id AND status = 'SOLD'
                RETURNING branch_id AS "BranchId", gross_wt AS "GrossWt", net_wt AS "NetWt", fine_wt AS "FineWt"
                """, new { Id = tagId }, scope.Transaction, cancellationToken: ct));
            // A posted bill's tag is always SOLD with this bill as its latest sale; anything else is refused at COMMIT too.
            if (tag is null) AppErrors.Conflict(MessageCodes.InvoiceVoidIncomplete, new { Key = id });
            await TagRepository.InsertMovementAsync(scope, tagId, MovementTypes.SaleVoid, null, tag.BranchId,
                tag.GrossWt, tag.NetWt, tag.FineWt, refDocType: DocumentTypes.SalesInvoice, refDocId: id, ct: ct);
        }
        return false;
    }

    private sealed record ReturnedTag(long BranchId, decimal GrossWt, decimal NetWt, decimal FineWt);

    /// <summary>
    /// The first HUID of this bill's pieces that is on another IN_STOCK tag, refused with its name. Another branch's tag
    /// number is never shown (D16).
    /// </summary>
    private async Task RefuseHuidClashAsync(long id, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var clash = await conn.QueryFirstOrDefaultAsync<HuidClash>(new CommandDefinition("""
            SELECT h.huid AS "Huid", o.tag_no AS "TagNo", o.branch_id AS "BranchId"
            FROM sales.invoice_line l
            JOIN inventory.tag_huid h  ON h.tag_id = l.tag_id
            JOIN inventory.tag_huid oh ON oh.huid = h.huid AND oh.in_stock AND oh.tag_id <> h.tag_id
            JOIN inventory.tag o       ON o.id = oh.tag_id
            WHERE l.invoice_id = @Id
            ORDER BY h.huid
            LIMIT 1
            """, new { Id = id }, tx, cancellationToken: ct));
        if (clash is null) return;
        if (clash.BranchId == context.BranchId) AppErrors.Conflict(MessageCodes.VoidHuidInStock, new { huid = clash.Huid, tagNo = clash.TagNo });
        AppErrors.Conflict(MessageCodes.VoidHuidInStockOtherBranch, new { huid = clash.Huid });
    }

    private sealed record HuidClash(string Huid, string TagNo, long BranchId);

    /// <summary>
    /// The stored void is this request's: same user, reason, refunds (in order) and old-gold answer. Only then is a repeat
    /// a success; another cashier's void, even an equal one, means money may have gone back twice.
    /// </summary>
    private bool IsOurs(InvoiceVoid stored, string reason, IReadOnlyList<BillPayment> refunds, bool oldGold) =>
        stored.VoidedBy == context.UserId
        && stored.Reason == reason
        && (stored.OldGoldReturned == true) == oldGold
        && stored.Refunds.Select(r => (r.Mode, r.Amount, r.Reference)).SequenceEqual(refunds.Select(r => (r.Mode, r.Amount, r.Reference)));

    /// <summary>"CASH ₹12,463.00, UPI ₹1,000.00 (UTR 4471)" for the "already cancelled" message; en-IN grouping.</summary>
    private static string RefundsText(IReadOnlyList<InvoiceRefundDto> refunds) =>
        refunds.Count == 0
            ? "₹0.00"
            : string.Join(", ", refunds.Select(r =>
                $"{r.Mode} ₹{r.Amount.ToString("N2", India)}" + (r.Reference is null ? "" : $" ({r.Reference})")));

    private static readonly TimeZoneInfo IndiaZone = TimeZoneInfo.FindSystemTimeZoneById(GridQuerySql.BusinessTimeZone);

    /// <summary>Every input error at once, before any lock. Amounts are never rounded: too many decimals is an error.</summary>
    private static (int RowVersion, string Reason, IReadOnlyList<BillPayment> Refunds, bool OldGold) Validate(VoidInvoiceRequest request)
    {
        var errors = new FieldErrors();
        if (request.RowVersion is null) errors.Add(MessageCodes.FieldRequired, "rowVersion");
        var reason = FieldErrors.Clean(request.Reason);
        if (reason is null) errors.Add(MessageCodes.VoidReasonRequired, "reason");
        errors.MaxLength("reason", reason, MaxReason);

        var rows = request.Refunds ?? [];
        if (rows.Count > MaxRefunds || rows.Any(r => r is null)) errors.Add(MessageCodes.ValidationError, "refunds");
        var refunds = new List<BillPayment>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not { } r) continue;
            var path = $"refunds[{i}]";
            var mode = FieldErrors.Clean(r.Mode)?.ToUpperInvariant() ?? "";
            var reference = FieldErrors.Clean(r.Reference);
            if (mode.Length == 0) errors.Add(MessageCodes.FieldRequired, $"{path}.mode");
            else if (!PaymentModes.All.Contains(mode)) errors.Add(MessageCodes.ValidationError, $"{path}.mode");
            if (r.Amount is null) errors.Add(MessageCodes.FieldRequired, $"{path}.amount");
            else if (r.Amount <= 0) errors.Add(MessageCodes.ValueMustBePositive, $"{path}.amount");
            else errors.Decimal($"{path}.amount", r.Amount, 14, 2);
            // The refund's own reference: the customer's payment reference is not copied (the screen leaves it empty).
            if (PaymentModes.NeedsReference(mode)) errors.Required($"{path}.reference", reference);
            errors.MaxLength($"{path}.reference", reference, 60);
            refunds.Add(new BillPayment(mode, r.Amount ?? 0, reference));
        }
        errors.ThrowIfAny();
        return (request.RowVersion!.Value, reason!, refunds, request.OldGoldReturned == true);
    }
}
