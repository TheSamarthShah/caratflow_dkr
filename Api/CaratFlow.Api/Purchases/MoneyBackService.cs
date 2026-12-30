using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Dapper;

namespace CaratFlow.Api.Purchases;

public sealed record MoneyBackRequest(Guid? SaveKey, long? SupplierId, string? Mode, decimal? Amount, string? Reference, DateOnly? ChequeDate, string? Note);

/// <param name="CorrectsNo">Set: this row only takes that one back.</param>
/// <param name="BalanceAfter">Below 0: the advance the supplier still holds.</param>
public sealed class MoneyBackDto
{
    public long Id { get; set; }
    public string MoneyBackNo { get; set; } = "";
    public DateOnly Day { get; set; }
    public long SupplierId { get; set; }
    public string SupplierName { get; set; } = "";
    public string Mode { get; set; } = "";
    public decimal Amount { get; set; }
    public string? Reference { get; set; }
    public DateOnly? ChequeDate { get; set; }
    public string? Note { get; set; }
    public long? CorrectsId { get; set; }
    public string? CorrectsNo { get; set; }
    public string? CorrectedByNo { get; set; }
    public decimal BalanceAfter { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
}

public sealed record MoneyBackResponse(MoneyBackDto MoneyBack, bool AlreadySaved, bool Different);

/// <summary>
/// Money a supplier gives back (D27 step 3): never more than the advance of ours they hold. The database works out that advance again
/// under the supplier's lock (migration 135).
/// <para>
/// CASH counts for section 186 like any cash the shop takes: from this person today as customer AND supplier together, in all branches
/// (<see cref="InvoiceRepository.CashTakenAsync"/>), and for one transaction on all days. ASSUMPTION for the CA: one transaction is one
/// advance, from the row that made it until the account is at 0 again.
/// </para>
/// <para>LOCK ORDER: branch (shared) → supplier → cash of the person → number series, as a bill: customer, then cash.</para>
/// </summary>
[Scoped]
public sealed class MoneyBackService(SupplierSave save, IClientDb db, IClientContext context, BillingSettings settings)
{
    public async Task<MoneyBackResponse> SaveAsync(MoneyBackRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = SupplierSave.Key(r.SaveKey, errors);
        var money = SupplierMoney.Check(r.Mode, r.Amount, r.Reference, r.ChequeDate, r.Note, errors);
        if (r.SupplierId is null) errors.Add(MessageCodes.FieldRequired, "supplierId");
        errors.ThrowIfAny();

        return await RunAsync(key, x => x.CorrectsId is null && x.SupplierId == r.SupplierId && new SupplierMoney(x.Mode, x.Amount, x.Reference, x.ChequeDate, x.Note) == money,
            async (_, today, scope, token) =>
        {
            money.CheckChequeDate(today);
            var supplier = r.SupplierId!.Value;
            await save.LockSupplierAsync(supplier, scope, token);
            if (await SupplierSave.ExistsAsync(SupplierDocument.MoneyBack, key, scope, token)) return null; // the twin committed while we waited

            var account = await SupplierAccounts.ReadOneAsync(supplier, scope.Connection, scope.Transaction, token);
            var advance = Math.Max(-account.Rows.Sum(x => x.Amount), 0m);
            if (money.Amount > advance) AppErrors.Validation(MessageCodes.MoneyBackTooMuch, "amount", new { advance });
            if (money.Mode == PaymentModes.Cash)
            {
                var phone = await scope.Connection.ExecuteScalarAsync<string?>(new CommandDefinition(
                    "SELECT NULLIF(btrim(phone), '') FROM core.parties WHERE id = @supplier", new { supplier }, scope.Transaction, cancellationToken: token));
                await InvoiceRepository.LockCashAsync(supplier, phone, scope, token);
                var earlier = await InvoiceRepository.CashTakenAsync(supplier, phone, today, scope, token); // in its own statement, after the wait
                var before = account.CashBackOfThisAdvance();
                var wrong = new[]
                {
                    CashLimitCheck.OneDay(earlier, money.Amount, settings.Compliance, "amount", MessageCodes.MoneyBackCashLimit),
                    CashLimitCheck.OneBill(before, before + money.Amount, new MessageKeys(["SUPPLIER_KIND_ADVANCE"]), settings.Compliance, "amount"),
                }.OfType<AppErrorDetail>().ToList();
                if (wrong.Count > 0) AppErrors.ValidationMany(wrong);
            }
            return await InsertAsync(key, supplier, money, null, today, scope, token);
        }, ct);
    }

    /// <summary>A mistake, or a cheque of the supplier that bounced: the whole amount taken back, dated today. Cash leaves this branch's drawer again.</summary>
    public async Task<MoneyBackResponse> CorrectAsync(long id, SupplierCorrectRequest r, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = SupplierSave.Key(r.SaveKey, errors);
        var note = FieldErrors.Clean(r.Note);
        errors.Required("note", note);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();
        return await RunAsync(key, x => x.CorrectsId == id && x.Note == note, async (_, today, scope, token) =>
        {
            await save.EnsureOwnAsync(SupplierDocument.MoneyBack, id, scope, token);
            return await InsertAsync(key, null, new SupplierMoney("", 0m, null, null, note), id, today, scope, token);
        }, ct);
    }

    private async Task<MoneyBackResponse> RunAsync(
        Guid key, Func<MoneyBackDto, bool> isSame, Func<BillingBranch, DateOnly, ClientWriteScope, CancellationToken, Task<long?>> write, CancellationToken ct)
    {
        var a = await save.RunAsync(SupplierDocument.MoneyBack, key, id => GetAsync(id, ct), isSame, write, ct);
        return new MoneyBackResponse(a.Document, a.AlreadySaved, a.Different);
    }

    private async Task<long?> InsertAsync(Guid key, long? supplierId, SupplierMoney m, long? correctsId, DateOnly today, ClientWriteScope scope, CancellationToken ct) =>
        await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO purchase.money_back (branch_id, save_key, business_day, supplier_id, mode, amount, reference, cheque_date, note, corrects_id)
            VALUES (@Branch, @key, @today, @supplierId, @Mode, @Amount, @Reference, @ChequeDate, @Note, @correctsId) RETURNING id
            """, new { Branch = context.BranchId, key, today, supplierId, m.Mode, m.Amount, m.Reference, m.ChequeDate, m.Note, correctsId }, scope.Transaction, cancellationToken: ct));

    /// <summary>One of this branch's rows (D2).</summary>
    public async Task<MoneyBackDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<MoneyBackDto>(new CommandDefinition("""
            SELECT m.id, m.money_back_no, m.business_day AS day, m.supplier_id, m.supplier_name, m.mode, m.amount, m.reference, m.cheque_date, m.note, m.corrects_id,
                   first.money_back_no AS corrects_no, second.money_back_no AS corrected_by_no, m.created_at,
                   (SELECT u.full_name FROM core.users u WHERE u.id = m.created_by) AS created_by,
                   (SELECT sum(b.amount) FROM purchase.account_entry b WHERE b.supplier_id = m.supplier_id AND b.id <= e.id) AS balance_after
            FROM purchase.money_back m
            JOIN purchase.account_entry e ON e.money_back_id = m.id
            LEFT JOIN purchase.money_back first ON first.id = m.corrects_id
            LEFT JOIN purchase.money_back second ON second.corrects_id = m.id
            WHERE m.id = @id AND m.branch_id = @Branch
            """, new { id, Branch = context.BranchId }, cancellationToken: ct));
        if (row is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return row;
    }
}
