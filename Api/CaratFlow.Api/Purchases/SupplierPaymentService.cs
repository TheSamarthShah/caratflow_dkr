using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Ledger;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>
/// Payments to suppliers (D27 step 2): written once, taken back only by an exact opposite. This class checks what was typed against the
/// dues as they are under the lock; number, supplier, cash of the day and account row come from the database (migration 134).
/// <para>LOCK ORDER: branch (shared) → supplier → payment number series. It never locks a bill.</para>
/// </summary>
[Scoped]
public sealed class SupplierPaymentService(
    InvoicePricer pricer, TransactionRunner transactions, IClientDb db, IClientContext context, TimeProvider clock)
{
    private const int MaxParts = 200, MaxDays = 366, DefaultDays = 30;

    private sealed record Money(string Mode, decimal Amount, string? Reference, DateOnly? ChequeDate, string? Note);

    public Task<SupplierPaymentResponse> PayAsync(SupplierPaymentRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = Key(request.SaveKey, errors);
        var money = Check(request, errors);
        if (request.SupplierId is null) errors.Add(MessageCodes.FieldRequired, "supplierId");
        var parts = request.Bills ?? [];
        if (parts.Count > MaxParts || parts.Any(p => p is not { EntryId: not null, Amount: not null, Due: not null })
            || parts.DistinctBy(p => p!.EntryId).Count() != parts.Count)
            errors.Add(MessageCodes.ValidationError, "bills");
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i]?.Amount is not { } amount) continue;
            if (amount <= 0) errors.Add(MessageCodes.ValueMustBePositive, $"bills[{i}].amount");
            else errors.Decimal($"bills[{i}].amount", amount, 14, 2);
        }
        errors.ThrowIfAny();
        var named = parts.Sum(p => p!.Amount!.Value);
        if (named > money.Amount) AppErrors.Validation(MessageCodes.SupplierPartsTooMuch, "bills", new { amount = money.Amount, named });

        return SaveAsync(key, stored => stored.CorrectsId is null && stored.SupplierId == request.SupplierId
                                        && new Money(stored.Mode, stored.Amount, stored.Reference, stored.ChequeDate, stored.Note) == money,
            async (branch, today, scope, token) =>
        {
            CheckChequeDate(money, today);
            await LockSupplierAsync(request.SupplierId!.Value, scope, token);
            if (await FindAsync(key, scope.Connection, scope.Transaction, token) is not null) return null; // the twin committed while we waited

            var account = await SupplierAccounts.ReadOneAsync(request.SupplierId.Value, scope.Connection, scope.Transaction, token);
            var now = account.Settle();
            var due = now.Open.ToDictionary(d => d.Entry.Id, d => d.Due);
            foreach (var part in parts)
            {
                var left = due.GetValueOrDefault(part!.EntryId!.Value);
                // Paid or cancelled since the screen read it: whoever pays must see that before the money leaves.
                if (left != part.Due)
                    AppErrors.Conflict(MessageCodes.SupplierDueChanged, new { bill = Name(account.Rows.FirstOrDefault(r => r.Id == part.EntryId)), due = left });
                if (part.Amount > left) AppErrors.Validation(MessageCodes.ValidationError, "bills");
            }

            // Two questions the screen asks once more. The sums come back with the answer, so a yes to another sum is no yes.
            var questions = new List<AppErrorDetail>();
            var owed = Math.Max(now.Balance, 0m);
            if (money.Amount > owed && request.Advance != money.Amount - owed)
                questions.Add(AppErrors.Detail(MessageCodes.SupplierMoreThanOwed, "advance", new { owed, extra = money.Amount - owed }));
            if (money.Mode == PaymentModes.Cash)
            {
                var earlier = await SupplierAccounts.CashOfDayAsync(request.SupplierId.Value, today, scope.Connection, scope.Transaction, token);
                var total = earlier + money.Amount;
                if (SupplierCashRule.IsAbove(total) && request.CashDayTotal != total)
                    questions.Add(AppErrors.Detail(MessageCodes.SupplierCashWarning, "cashDayTotal", new { limit = SupplierCashRule.DayLimit, total, earlier }));
            }
            if (questions.Count > 0) AppErrors.ValidationMany(questions);

            var id = await InsertAsync(key, request.SupplierId, money, correctsId: null, branch, today, scope, token);
            foreach (var part in parts)
            {
                await scope.Connection.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO purchase.payment_bill (payment_id, entry_id, amount) VALUES (@id, @EntryId, @Amount)",
                    new { id, part!.EntryId, part.Amount }, scope.Transaction, cancellationToken: token));
            }
            return id;
        }, ct);
    }

    /// <summary>
    /// The whole payment taken back, dated today: a mistake, or a cheque that bounced. Only by the branch that paid: cash comes back into
    /// that drawer. The database copies everything from the first payment, so nothing but the reason can differ.
    /// </summary>
    public Task<SupplierPaymentResponse> CorrectAsync(long id, SupplierCorrectRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = Key(request.SaveKey, errors);
        var note = FieldErrors.Clean(request.Note);
        errors.Required("note", note);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();

        return SaveAsync(key, stored => stored.CorrectsId == id && stored.Note == note, async (branch, today, scope, token) =>
        {
            if (!await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS (SELECT 1 FROM purchase.payment WHERE id = @id AND branch_id = @Branch)", new { id, Branch = context.BranchId },
                    scope.Transaction, cancellationToken: token)))
                AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
            return await InsertAsync(key, supplierId: null, new Money("", 0m, null, null, note), id, branch, today, scope, token);
        }, ct);
    }

    // ---- checks ------------------------------------------------------------------------------------------------------------

    /// <summary>All zeros is what a broken client sends; as a key it would make every such payment "the same".</summary>
    internal static Guid Key(Guid? key, FieldErrors errors)
    {
        if (key is null || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "saveKey");
        return key ?? Guid.Empty;
    }

    /// <summary>Amounts are never rounded: too many decimals is an error.</summary>
    private static Money Check(SupplierPaymentRequest r, FieldErrors errors)
    {
        var mode = FieldErrors.Clean(r.Mode)?.ToUpperInvariant() ?? "";
        var (reference, note) = (FieldErrors.Clean(r.Reference), FieldErrors.Clean(r.Note));
        if (mode.Length == 0) errors.Add(MessageCodes.FieldRequired, "mode");
        else if (mode == PaymentModes.Card || !PaymentModes.All.Contains(mode)) errors.Add(MessageCodes.ValidationError, "mode");
        if (r.Amount is null) errors.Add(MessageCodes.FieldRequired, "amount");
        else if (r.Amount <= 0) errors.Add(MessageCodes.ValueMustBePositive, "amount");
        else errors.Decimal("amount", r.Amount, 14, 2);
        if (PaymentModes.NeedsReference(mode)) errors.Required("reference", reference);
        errors.MaxLength("reference", reference, 60);
        errors.MaxLength("note", note, 200);
        if (mode == PaymentModes.Cheque && r.ChequeDate is null) errors.Add(MessageCodes.FieldRequired, "chequeDate");
        if (mode != PaymentModes.Cheque && r.ChequeDate is not null) errors.Add(MessageCodes.ValidationError, "chequeDate");
        return new Money(mode, r.Amount ?? 0m, reference, r.ChequeDate, note);
    }

    private static void CheckChequeDate(Money money, DateOnly today)
    {
        var (from, to) = (ChequeDates.Earliest(today), ChequeDates.Latest(today));
        if (money.ChequeDate is { } date && (date < from || date > to))
            AppErrors.Validation(MessageCodes.SupplierChequeDate, "chequeDate", new { from = Shown(from), to = Shown(to) });
    }

    private static string Shown(DateOnly day) => day.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>An active supplier of this branch, locked (FOR NO KEY UPDATE): bills, cancels and other payments of theirs wait here.</summary>
    private async Task LockSupplierAsync(long supplierId, ClientWriteScope scope, CancellationToken ct)
    {
        var party = await scope.Connection.QuerySingleOrDefaultAsync<(long? BranchId, bool Active, bool Supplier)?>(new CommandDefinition(
            "SELECT branch_id, is_active, is_supplier FROM core.parties WHERE id = @supplierId FOR NO KEY UPDATE", new { supplierId }, scope.Transaction, cancellationToken: ct));
        if (party is not { } p || (p.BranchId is { } owner && owner != context.BranchId)) AppErrors.Validation(MessageCodes.SupplierNotFound, "supplierId");
        else if (!p.Active || !p.Supplier) AppErrors.Conflict(MessageCodes.SupplierInactive);
    }

    private static object Name(SupplierEntry? row) => row?.DocNo is { } no ? no : new MessageKeys(["SUPPLIER_KIND_OPENING"]);

    // ---- writing -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Safe to send again: the key is looked up first, before any check, because a repeat of a payment that did arrive must answer it even
    /// if the bill is paid by now. <paramref name="write"/> looks again under the supplier's lock; the unique index is the last stop.
    /// </summary>
    private async Task<SupplierPaymentResponse> SaveAsync(
        Guid key, Func<SupplierPaymentDto, bool> isSame, Func<BillingBranch, DateOnly, ClientWriteScope, CancellationToken, Task<long?>> write, CancellationToken ct)
    {
        if (await StoredAsync() is { } stored) return stored;
        try
        {
            var id = await transactions.ExecuteAsync(async (scope, token) =>
            {
                var branch = await pricer.BranchAsync(scope, token); // FOR SHARE: a count of the drawer waits for us, or we for it
                return await write(branch, clock.TodayIst(), scope, token); // the clock is read once, after that wait
            }, ct);
            if (id is { } written) return new SupplierPaymentResponse(await GetAsync(written, ct), AlreadySaved: false, Different: false);
        }
        catch (Exception ex) when (ex is PostgresException or AppException)
        {
            // The same save at the same moment: this one failed on what the first one stored, and the key is there now.
            if (await StoredAsync() is { } first) return first;
            throw;
        }
        return await StoredAsync() ?? throw new AppException(MessageCodes.ConcurrencyConflict, StatusCodes.Status409Conflict);

        async Task<SupplierPaymentResponse?> StoredAsync()
        {
            Found? found;
            await using (var conn = await db.OpenAsync(ct)) found = await FindAsync(key, conn, null, ct);
            if (found is null) return null;
            if (found.BranchId != context.BranchId) AppErrors.Conflict(MessageCodes.SupplierKeyOtherBranch);
            var payment = await GetAsync(found.Id, ct);
            return new SupplierPaymentResponse(payment, AlreadySaved: true, Different: !isSame(payment));
        }
    }

    private sealed record Found(long Id, long BranchId);

    private static Task<Found?> FindAsync(Guid key, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<Found>(new CommandDefinition(
            """SELECT id AS "Id", branch_id AS "BranchId" FROM purchase.payment WHERE save_key = @key""", new { key }, tx, cancellationToken: ct));

    private async Task<long?> InsertAsync(
        Guid key, long? supplierId, Money money, long? correctsId, BillingBranch branch, DateOnly today, ClientWriteScope scope, CancellationToken ct) =>
        await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO purchase.payment (branch_id, save_key, business_day, supplier_id, mode, amount, reference, cheque_date, note, corrects_id,
                                          seller_name, seller_legal_name, seller_address, seller_phone, seller_gstin)
            VALUES (@Branch, @key, @today, @supplierId, @Mode, @Amount, @Reference, @ChequeDate, @Note, @correctsId, @Name, @LegalName, @Address, @Phone, @Gstin)
            RETURNING id
            """, new
        {
            Branch = context.BranchId, key, today, supplierId, money.Mode, money.Amount, money.Reference, money.ChequeDate, money.Note, correctsId,
            branch.Name, branch.LegalName, Address = ShopDetails.PrintedAddress(branch), branch.Phone, branch.Gstin,
        }, scope.Transaction, cancellationToken: ct));

    // ---- reading: this branch's payments (D2) --------------------------------------------------------------------------------

    /// <summary>The next copy of the voucher. Its number, user and time come from the database, which queues two people on the supplier's lock.</summary>
    public Task<SupplierPaymentPrint> PrintAsync(long id, CancellationToken ct) => transactions.ExecuteAsync(async (scope, token) =>
    {
        // INSERT ... SELECT: no row for another branch's payment, so no copy is counted for it.
        var copy = await scope.Connection.QuerySingleOrDefaultAsync<Copy>(new CommandDefinition("""
            INSERT INTO purchase.payment_print (payment_id) SELECT id FROM purchase.payment WHERE id = @id AND branch_id = @Branch
            RETURNING copy_no AS "No", printed_at AS "At", (SELECT u.full_name FROM core.users u WHERE u.id = printed_by) AS "By"
            """, new { id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token));
        if (copy is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return new SupplierPaymentPrint(copy.No, copy.At, copy.By, await ReadAsync(id, scope.Connection, scope.Transaction, token));
    }, ct);

    private sealed class Copy
    {
        public int No { get; set; }
        public DateTimeOffset At { get; set; }
        public string By { get; set; } = "";
    }

    public async Task<SupplierPaymentDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await ReadAsync(id, conn, null, ct);
    }

    private async Task<SupplierPaymentDto> ReadAsync(long id, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var r = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition("""
            SELECT p.id, p.payment_no, p.business_day, p.supplier_id, p.supplier_name, p.supplier_gstin, p.supplier_phone, p.mode, p.amount, p.reference,
                   p.cheque_date, p.note, p.cash_day_total, p.corrects_id, first.payment_no AS corrects_no, second.id AS corrected_by_id,
                   second.payment_no AS corrected_by_no, p.seller_name, p.seller_legal_name, p.seller_address, p.seller_phone, p.seller_gstin, p.created_at,
                   (SELECT u.full_name FROM core.users u WHERE u.id = p.created_by) AS created_by,
                   (SELECT sum(b.amount) FROM purchase.account_entry b WHERE b.supplier_id = p.supplier_id AND b.id <= e.id) AS balance_after,
                   (SELECT count(*)::int FROM purchase.payment_print x WHERE x.payment_id = p.id) AS copies
            FROM purchase.payment p
            JOIN purchase.account_entry e ON e.payment_id = p.id
            LEFT JOIN purchase.payment first ON first.id = p.corrects_id
            LEFT JOIN purchase.payment second ON second.corrects_id = p.id
            WHERE p.id = @id AND p.branch_id = @Branch
            """, new { id, Branch = context.BranchId }, tx, cancellationToken: ct));
        if (r is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        var parts = (await conn.QueryAsync<SupplierPaymentPart>(new CommandDefinition("""
            SELECT x.entry_id AS "EntryId", e.kind AS "Kind", b.bill_no AS "DocNo", b.supplier_bill_no AS "SupplierBillNo", x.amount AS "Amount"
            FROM purchase.payment_bill x JOIN purchase.account_entry e ON e.id = x.entry_id LEFT JOIN purchase.bill b ON b.id = e.bill_id
            WHERE x.payment_id = @id ORDER BY x.entry_id
            """, new { id }, tx, cancellationToken: ct))).AsList();
        return new SupplierPaymentDto(r.Id, r.PaymentNo, r.BusinessDay, r.SupplierId, r.SupplierName, r.SupplierGstin, r.SupplierPhone, r.Mode, r.Amount,
            r.Reference, r.ChequeDate, r.Note, r.CashDayTotal, r.CorrectsId, r.CorrectsNo, r.CorrectedById, r.CorrectedByNo, r.BalanceAfter, parts,
            new InvoiceSeller(r.SellerName, r.SellerLegalName, r.SellerAddress, r.SellerPhone, StateCode: null, r.SellerGstin, BisNo: null),
            r.CreatedAt, r.CreatedBy, r.Copies);
    }

    private sealed class Row
    {
        public long Id { get; set; }
        public string PaymentNo { get; set; } = "";
        public DateOnly BusinessDay { get; set; }
        public long SupplierId { get; set; }
        public string SupplierName { get; set; } = "";
        public string? SupplierGstin { get; set; }
        public string? SupplierPhone { get; set; }
        public string Mode { get; set; } = "";
        public decimal Amount { get; set; }
        public string? Reference { get; set; }
        public DateOnly? ChequeDate { get; set; }
        public string? Note { get; set; }
        public decimal? CashDayTotal { get; set; }
        public long? CorrectsId { get; set; }
        public string? CorrectsNo { get; set; }
        public long? CorrectedById { get; set; }
        public string? CorrectedByNo { get; set; }
        public string? SellerName { get; set; }
        public string? SellerLegalName { get; set; }
        public string? SellerAddress { get; set; }
        public string? SellerPhone { get; set; }
        public string? SellerGstin { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public string CreatedBy { get; set; } = "";
        public decimal BalanceAfter { get; set; }
        public int Copies { get; set; }
    }

    /// <summary>
    /// The list the bank statement is compared with (D27): every payment and every correction of this branch on its own day, with its
    /// reference, and the sums per mode over the same rows.
    /// </summary>
    public async Task<SupplierPaymentList> ListAsync(SupplierPaymentListRequest r, CancellationToken ct)
    {
        var show = FieldErrors.Clean(r.Show)?.ToUpperInvariant() ?? "DAYS";
        var mode = FieldErrors.Clean(r.Mode)?.ToUpperInvariant();
        var today = clock.TodayIst();
        var to = r.To ?? today;
        var from = r.From ?? to.AddDays(-DefaultDays);
        var errors = new FieldErrors();
        if (show is not ("DAYS" or "CHEQUES")) errors.Add(MessageCodes.ValidationError, "show");
        if (mode is not null && (mode == PaymentModes.Card || !PaymentModes.All.Contains(mode))) errors.Add(MessageCodes.ValidationError, "mode");
        if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "to");
        else if (to.DayNumber - from.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "to", new { days = MaxDays });
        errors.ThrowIfAny();

        var where = show == "CHEQUES"
            ? "AND p.cheque_date >= @today AND p.corrects_id IS NULL AND second.id IS NULL ORDER BY p.cheque_date, p.id"
            : "AND p.business_day BETWEEN @from AND @to AND (@mode::text IS NULL OR p.mode = @mode) ORDER BY p.business_day DESC, p.id DESC";
        await using var conn = await db.OpenAsync(ct);
        var rows = (await conn.QueryAsync<SupplierPaymentRow>(new CommandDefinition($"""
            SELECT p.id AS "Id", p.business_day AS "Day", p.payment_no AS "PaymentNo", p.supplier_id AS "SupplierId", p.supplier_name AS "SupplierName",
                   p.mode AS "Mode", p.reference AS "Reference", p.cheque_date AS "ChequeDate",
                   CASE WHEN p.corrects_id IS NULL THEN p.amount ELSE -p.amount END AS "Amount",
                   (SELECT u.full_name FROM core.users u WHERE u.id = p.created_by) AS "CreatedBy",
                   first.payment_no AS "CorrectsNo", second.payment_no AS "CorrectedByNo"
            FROM purchase.payment p
            LEFT JOIN purchase.payment first ON first.id = p.corrects_id
            LEFT JOIN purchase.payment second ON second.corrects_id = p.id
            WHERE p.branch_id = @Branch AND (@supplier::bigint IS NULL OR p.supplier_id = @supplier) {where}
            """, new { Branch = context.BranchId, today, from, to, mode, supplier = r.SupplierId }, cancellationToken: ct))).AsList();
        var sums = rows.GroupBy(x => x.Mode).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new SupplierModeSum(g.Key, g.Count(x => x.Amount > 0), g.Where(x => x.Amount > 0).Sum(x => x.Amount), -g.Where(x => x.Amount < 0).Sum(x => x.Amount)))
            .ToList();
        return new SupplierPaymentList(today, from, to, rows, sums);
    }
}
