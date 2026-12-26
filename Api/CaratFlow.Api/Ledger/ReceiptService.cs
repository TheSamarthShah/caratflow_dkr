using System.Data;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Ledger;

/// <summary>
/// Receipts (D24): money from a customer, credit paid back, and the correction of either. Each has its own number, is written
/// once with its account row in ONE transaction, and never changes.
/// <para>
/// LOCK ORDER, the bill's (InvoicePostService) without the tags: branch (shared) → customer → cash: party, then phone → the
/// receipt number series. A receipt never locks a bill: it names the bill's account row (migration 124).
/// </para>
/// </summary>
[Scoped]
public sealed class ReceiptService(
    InvoicePricer pricer, TransactionRunner transactions, IClientDb db, IClientContext context, BillingSettings settings, TimeProvider clock)
{
    private const int MaxParts = 200;
    private const string KeyIndex = "receipt_receipt_key_key";

    private sealed record Money(string Mode, decimal Amount, string? Reference, string? Note);

    /// <summary>What is written, whichever of the three it is.</summary>
    private sealed record NewReceipt(
        Guid Key, string Direction, Money Money, LockedParty Party, long? CorrectsId, long? CorrectsEntryId, IReadOnlyList<NamedMoney> Parts);

    // ---- the three kinds ---------------------------------------------------------------------------------------------------

    public Task<ReceiptResponse> ReceiveAsync(ReceiptRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = Key(request.ReceiptKey, errors);
        var money = Check(request.Mode, request.Amount, request.Reference, request.Note, errors, noteNeeded: false);
        if (request.PartyId is null) errors.Add(MessageCodes.FieldRequired, "partyId");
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
        if (named > money.Amount) AppErrors.Validation(MessageCodes.ReceiptPartsTooMuch, "bills", new { amount = money.Amount, named });

        return SaveAsync(key, request.PartyId, money, "IN", correctsId: null, async (branchDay, scope, token) =>
        {
            var party = await CustomerAsync(request.PartyId!.Value, scope, token);
            if (await FindAsync(key, scope.Connection, scope.Transaction, token) is not null) return null; // the twin committed while we waited

            // Cash: the locks first, then the sum in its own statement (see InvoicePostService, step 3).
            var isCash = money.Mode == PaymentModes.Cash;
            if (isCash) await InvoiceRepository.LockCashAsync(party.Id, party.Phone, scope, token);
            var earlierCash = isCash ? await InvoiceRepository.CashTakenAsync(party.Id, party.Phone, branchDay, scope, token) : 0m;

            var account = await AccountRepository.ReadOneAsync(party.Id, withCash: isCash, scope.Connection, scope.Transaction, token);
            var now = account.Settle();
            var dueNow = now.Open.ToDictionary(d => d.Entry.Id);
            foreach (var part in parts)
            {
                var debt = dueNow.GetValueOrDefault(part!.EntryId!.Value);
                // Paid, voided or corrected since the screen read it: the counter must see that before taking the money.
                if ((debt?.Due ?? 0m) != part.Due)
                {
                    var row = debt?.Entry ?? account.Rows.FirstOrDefault(r => r.Id == part.EntryId);
                    AppErrors.Conflict(MessageCodes.ReceiptDueChanged, new { bill = Name(row), due = debt?.Due ?? 0m });
                }
                if (part.Amount > part.Due) AppErrors.Validation(MessageCodes.ValidationError, "bills");
            }

            var extra = money.Amount - Math.Max(now.Balance, 0m);
            if (extra > 0 && request.KeepAsCredit != true)
                AppErrors.Validation(MessageCodes.ReceiptMoreThanOwed, "keepAsCredit", new { owes = Math.Max(now.Balance, 0m), extra });

            var list = parts.Select(p => new NamedMoney(0, p!.EntryId!.Value, p.Amount!.Value)).ToList();
            if (isCash) RefuseTooMuchCash(earlierCash, money.Amount, account, now, list, branchDay);
            return new NewReceipt(key, "IN", money, party, null, null, list);
        }, ct);
    }

    public Task<ReceiptResponse> PayBackAsync(PayBackRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = Key(request.ReceiptKey, errors);
        var money = Check(request.Mode, request.Amount, request.Reference, request.Note, errors, noteNeeded: true);
        if (request.PartyId is null) errors.Add(MessageCodes.FieldRequired, "partyId");
        errors.ThrowIfAny();

        return SaveAsync(key, request.PartyId, money, "OUT", correctsId: null, async (_, scope, token) =>
        {
            var party = await CustomerAsync(request.PartyId!.Value, scope, token);
            if (await FindAsync(key, scope.Connection, scope.Transaction, token) is not null) return null;
            var credit = Math.Max(-await AccountRepository.BalanceAsync(party.Id, scope.Connection, scope.Transaction, token), 0m);
            if (money.Amount > credit) AppErrors.Validation(MessageCodes.PayBackTooMuch, "amount", new { credit });
            return new NewReceipt(key, "OUT", money, party, null, null, []);
        }, ct);
    }

    /// <summary>
    /// The whole receipt the other way, dated today. Only the branch that wrote it: the money went into or out of that drawer.
    /// For section 186 it comes off the day and the bill of the FIRST receipt; in the drawer it counts today (D24).
    /// </summary>
    public Task<ReceiptResponse> CorrectAsync(long id, CorrectReceiptRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var key = Key(request.ReceiptKey, errors);
        var note = FieldErrors.Clean(request.Note);
        errors.Required("note", note);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();

        return SaveAsync(key, partyId: null, money: null, direction: null, correctsId: id, async (_, scope, token) =>
        {
            var first = await scope.Connection.QuerySingleOrDefaultAsync<First>(new CommandDefinition("""
                SELECT r.party_id AS "PartyId", r.direction AS "Direction", r.mode AS "Mode", r.amount AS "Amount", r.reference AS "Reference",
                       r.corrects_id AS "CorrectsId", e.id AS "EntryId"
                FROM ledger.receipt r JOIN ledger.account_entry e ON e.receipt_id = r.id
                WHERE r.id = @Id AND r.branch_id = @Branch
                """, new { Id = id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token));
            if (first is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
            if (first.CorrectsId is not null) AppErrors.BusinessRule(MessageCodes.AccountCorrectionInvalid);
            var party = (await AccountRepository.LockPartyAsync(first.PartyId, scope, token))!;
            if (await FindAsync(key, scope.Connection, scope.Transaction, token) is not null) return null;
            // Under the customer's lock, so two managers can't both pass; the unique index would stop the second anyway.
            if (await scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS (SELECT 1 FROM ledger.receipt WHERE corrects_id = @Id)", new { Id = id }, scope.Transaction, cancellationToken: token)))
                AppErrors.Conflict(MessageCodes.ReceiptAlreadyCorrected);
            return new NewReceipt(key, first.Direction == "IN" ? "OUT" : "IN", new Money(first.Mode, first.Amount, first.Reference, note), party,
                id, first.EntryId, []);
        }, ct);
    }

    private sealed record First(long PartyId, string Direction, string Mode, decimal Amount, string? Reference, long? CorrectsId, long EntryId);

    // ---- checks ------------------------------------------------------------------------------------------------------------

    /// <summary>All zeros is what a broken client sends; as a key it would make every such receipt "the same".</summary>
    private static Guid Key(Guid? key, FieldErrors errors)
    {
        if (key is null || key == Guid.Empty) errors.Add(MessageCodes.ValidationError, "receiptKey");
        return key ?? Guid.Empty;
    }

    /// <summary>Amounts are never rounded: too many decimals is an error.</summary>
    private static Money Check(string? mode, decimal? amount, string? reference, string? note, FieldErrors errors, bool noteNeeded)
    {
        var m = FieldErrors.Clean(mode)?.ToUpperInvariant() ?? "";
        var r = FieldErrors.Clean(reference);
        var n = FieldErrors.Clean(note);
        if (m.Length == 0) errors.Add(MessageCodes.FieldRequired, "mode");
        else if (!PaymentModes.All.Contains(m)) errors.Add(MessageCodes.ValidationError, "mode");
        if (amount is null) errors.Add(MessageCodes.FieldRequired, "amount");
        else if (amount <= 0) errors.Add(MessageCodes.ValueMustBePositive, "amount");
        else errors.Decimal("amount", amount, 14, 2);
        if (PaymentModes.NeedsReference(m)) errors.Required("reference", r);
        errors.MaxLength("reference", r, 60);
        if (noteNeeded) errors.Required("note", n);
        errors.MaxLength("note", n, 200);
        return new Money(m, amount ?? 0m, r, n);
    }

    /// <summary>A customer this branch may bill (D2), locked. A customer with a balance can't be deactivated, so none is out of reach.</summary>
    private async Task<LockedParty> CustomerAsync(long partyId, ClientWriteScope scope, CancellationToken ct)
    {
        var party = await AccountRepository.LockPartyAsync(partyId, scope, ct);
        if (party is not { IsActive: true, IsCustomer: true } || (party.BranchId is { } owner && owner != context.BranchId))
            AppErrors.Validation(MessageCodes.PartyNotFound, field: "partyId");
        return party;
    }

    /// <summary>Section 186: this person today, and every bill this cash goes to, by name or as the oldest.</summary>
    private void RefuseTooMuchCash(
        decimal earlierToday, decimal cash, AccountRows account, AccountState before, IReadOnlyList<NamedMoney> parts, DateOnly day)
    {
        var errors = new List<AppErrorDetail>();
        if (CashLimitCheck.OneDay(earlierToday, cash, settings.Compliance, "amount", MessageCodes.CashReceiptLimitReached) is { } tooMuch) errors.Add(tooMuch);

        const long thisReceipt = -1;
        var after = account.SettleWith(
            new EntryRow { Kind = EntryKinds.Receipt, Mode = PaymentModes.Cash, Amount = -cash, BusinessDay = day, ReceiptId = thisReceipt },
            parts.Select(p => p with { ReceiptId = thisReceipt }).ToList());
        var cashBefore = before.Debts.ToDictionary(d => d.Entry.Id, d => d.Cash);
        foreach (var debt in after.Debts)
        {
            if (CashLimitCheck.OneBill(cashBefore[debt.Entry.Id], debt.Cash, Name(debt.Entry), settings.Compliance, "amount") is { } problem)
                errors.Add(problem);
        }
        if (errors.Count > 0) AppErrors.ValidationMany(errors);
    }

    /// <summary>A bill by its number, an opening balance or a credit paid back by its name in the user's language.</summary>
    private static object Name(EntryRow? row) => row?.DocNo is { } no ? no : new MessageKeys([$"UDHAAR_KIND_{row?.Kind ?? EntryKinds.Bill}"]);

    // ---- writing -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Safe to send again (D18 "No answer"): the key is looked up first, before any check, because a repeat of a receipt that
    /// did arrive must answer it even if the bill is paid by now. <paramref name="prepare"/> looks again under the customer's
    /// lock and returns null when the twin is there; the unique index is the last stop.
    /// </summary>
    private async Task<ReceiptResponse> SaveAsync(
        Guid key, long? partyId, Money? money, string? direction, long? correctsId,
        Func<DateOnly, ClientWriteScope, CancellationToken, Task<NewReceipt?>> prepare, CancellationToken ct)
    {
        if (await StoredAsync() is { } stored) return stored;
        long? id;
        try
        {
            id = await transactions.ExecuteAsync(async (scope, token) =>
            {
                var branch = await pricer.BranchAsync(scope, token);
                RefuseMissingShopDetails(branch);
                var today = clock.TodayIst(); // read once, after the wait for the branch
                return await prepare(today, scope, token) is { } receipt ? await InsertAsync(receipt, branch, today, scope, token) : (long?)null;
            }, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && ex.ConstraintName == KeyIndex)
        {
            id = null;
        }
        if (id is { } written) return new ReceiptResponse(await GetAsync(written, ct), AlreadySaved: false, Different: false);
        return await StoredAsync() ?? throw new AppException(MessageCodes.ConcurrencyConflict, StatusCodes.Status409Conflict);

        async Task<ReceiptResponse?> StoredAsync()
        {
            Found? found;
            await using (var conn = await db.OpenAsync(ct)) found = await FindAsync(key, conn, null, ct);
            if (found is null) return null;
            if (found.BranchId != context.BranchId) AppErrors.Conflict(MessageCodes.ReceiptKeyOtherBranch);
            var receipt = await GetAsync(found.Id, ct);
            var same = receipt.CorrectsId == correctsId
                       && (money is null || (receipt.PartyId == partyId && receipt.Direction == direction
                                             && new Money(receipt.Mode, receipt.Amount, receipt.Reference, receipt.Note) == money));
            return new ReceiptResponse(receipt, AlreadySaved: true, Different: !same);
        }
    }

    private sealed record Found(long Id, long BranchId);

    private static Task<Found?> FindAsync(Guid key, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<Found>(new CommandDefinition(
            """SELECT id AS "Id", branch_id AS "BranchId" FROM ledger.receipt WHERE receipt_key = @key""", new { key }, tx, cancellationToken: ct));

    /// <summary>What a receipt itself needs: a number, and who gives it. A shop still waiting for its GSTIN may take money.</summary>
    private static void RefuseMissingShopDetails(BillingBranch branch)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(branch.LegalName) && string.IsNullOrWhiteSpace(branch.Name)) missing.Add("BRANCH_LEGAL_NAME");
        if (string.IsNullOrWhiteSpace(branch.Address)) missing.Add("BRANCH_ADDRESS");
        if (branch.InvoicePrefix is null) missing.Add("BRANCH_INVOICE_PREFIX");
        if (missing.Count > 0)
            AppErrors.BusinessRule(MessageCodes.ReceiptShopDetailsMissing, new { branch = branch.Name, missing = new MessageKeys(missing) });
    }

    /// <summary>The number comes last of the locks, so the branch's series waits only for these inserts. A rollback gives it back.</summary>
    private async Task<long> InsertAsync(NewReceipt r, BillingBranch branch, DateOnly today, ClientWriteScope scope, CancellationToken ct)
    {
        var year = today.FiscalYear();
        var number = await scope.Connection.ExecuteScalarAsync<int?>(new CommandDefinition("""
            INSERT INTO ledger.receipt_number_series AS s (branch_id, fiscal_year, last_no) VALUES (@Branch, @year, 1)
            ON CONFLICT (branch_id, fiscal_year) DO UPDATE SET last_no = s.last_no + 1 WHERE s.last_no < 999999
            RETURNING last_no
            """, new { Branch = context.BranchId, year }, scope.Transaction, cancellationToken: ct));
        if (number is null) AppErrors.BusinessRule(MessageCodes.ReceiptSeriesFull, new { branch = branch.Name });

        var id = await scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO ledger.receipt (branch_id, receipt_no, fiscal_year, receipt_date, party_id, party_name, party_phone, direction, mode,
                                        amount, reference, note, corrects_id, receipt_key,
                                        seller_name, seller_legal_name, seller_address, seller_phone, seller_gstin)
            VALUES (@Branch, @No, @year, @today, @PartyId, @PartyName, @PartyPhone, @Direction, @Mode, @Amount, @Reference, @Note, @CorrectsId, @Key,
                    @Name, @LegalName, @Address, @Phone, @Gstin)
            RETURNING id
            """, new
        {
            Branch = context.BranchId, No = $"{branch.InvoicePrefix}/R{year % 100:D2}{(year + 1) % 100:D2}/{number:D6}", year, today,
            PartyId = r.Party.Id, PartyName = r.Party.Name, PartyPhone = FieldErrors.Clean(r.Party.Phone), r.Direction, r.Money.Mode, r.Money.Amount,
            r.Money.Reference, r.Money.Note, r.CorrectsId, r.Key,
            branch.Name, branch.LegalName, Address = ShopDetails.PrintedAddress(branch), branch.Phone, branch.Gstin,
        }, scope.Transaction, cancellationToken: ct));

        // Money in lowers what the customer owes, money out raises it; a correction is a row of the same kind the other way.
        var kind = r.Direction == "IN" == r.CorrectsId is null ? EntryKinds.Receipt : EntryKinds.PaidBack;
        await AccountRepository.InsertAsync(new EntryRow
        {
            PartyId = r.Party.Id, BranchId = context.BranchId, BusinessDay = today, Kind = kind,
            Amount = r.Direction == "IN" ? -r.Money.Amount : r.Money.Amount, ReceiptId = id, CorrectsId = r.CorrectsEntryId,
        }, scope, ct);
        foreach (var part in r.Parts)
        {
            await scope.Connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO ledger.receipt_bill (receipt_id, entry_id, amount) VALUES (@id, @EntryId, @Amount)",
                new { id, part.EntryId, part.Amount }, scope.Transaction, cancellationToken: ct));
        }
        return id;
    }

    // ---- reading: this branch's receipts (D2) --------------------------------------------------------------------------------

    /// <summary>
    /// The next copy of a receipt's print. Its number, user and time are set by the database (migration 129), which queues two
    /// counters on the customer's lock. The receipt is read after that on the same connection, so a correction made meanwhile is
    /// on the paper.
    /// </summary>
    public Task<ReceiptPrintResponse> PrintAsync(long id, CancellationToken ct) => transactions.ExecuteAsync(async (scope, token) =>
    {
        // INSERT ... SELECT: no row for another branch's receipt (D2), so no copy is counted for it.
        var copy = await scope.Connection.QuerySingleOrDefaultAsync<Copy>(new CommandDefinition("""
            INSERT INTO ledger.receipt_print (receipt_id) SELECT id FROM ledger.receipt WHERE id = @id AND branch_id = @Branch
            RETURNING copy_no AS "No", printed_at AS "At", printed_by AS "By"
            """, new { id, Branch = context.BranchId }, scope.Transaction, cancellationToken: token));
        if (copy is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return new ReceiptPrintResponse(copy.No, copy.At, copy.By, await ReadAsync(id, scope.Connection, scope.Transaction, token));
    }, ct);

    private sealed class Copy
    {
        public int No { get; set; }
        public DateTimeOffset At { get; set; }
        public string By { get; set; } = "";
    }

    public async Task<ReceiptDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await ReadAsync(id, conn, null, ct);
    }

    private async Task<ReceiptDto> ReadAsync(long id, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var r = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition("""
            SELECT r.*, e.kind, first.receipt_no AS corrects_no, second.id AS corrected_by_id, second.receipt_no AS corrected_by_no,
                   (SELECT sum(b.amount) FROM ledger.account_entry b WHERE b.party_id = r.party_id AND b.id <= e.id) AS balance_after,
                   (SELECT count(*)::int FROM ledger.receipt_print p WHERE p.receipt_id = r.id) AS copies
            FROM ledger.receipt r
            JOIN ledger.account_entry e ON e.receipt_id = r.id
            LEFT JOIN ledger.receipt first ON first.id = r.corrects_id
            LEFT JOIN ledger.receipt second ON second.corrects_id = r.id
            WHERE r.id = @Id AND r.branch_id = @Branch
            """, new { Id = id, Branch = context.BranchId }, tx, cancellationToken: ct));
        if (r is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        var parts = (await conn.QueryAsync<ReceiptPart>(new CommandDefinition("""
            SELECT rb.entry_id AS "EntryId", e.kind AS "Kind", i.invoice_no AS "DocNo", COALESCE(e.owed_since, e.business_day) AS "Since",
                   rb.amount AS "Amount"
            FROM ledger.receipt_bill rb
            JOIN ledger.account_entry e ON e.id = rb.entry_id
            LEFT JOIN sales.invoice i ON i.id = e.invoice_id
            WHERE rb.receipt_id = @Id ORDER BY 4, 1
            """, new { Id = id }, tx, cancellationToken: ct))).AsList();

        return new ReceiptDto(r.Id, r.ReceiptNo, r.ReceiptDate, r.Kind, r.Direction, r.PartyId, r.PartyName, r.PartyPhone, r.Mode, r.Amount,
            r.Reference, r.Note, r.CorrectsId, r.CorrectsNo, r.CorrectedById, r.CorrectedByNo, r.BalanceAfter, parts,
            new InvoiceSeller(r.SellerName, r.SellerLegalName, r.SellerAddress, r.SellerPhone, StateCode: null, r.SellerGstin, BisNo: null),
            r.CreatedAt, r.CreatedBy, r.Copies);
    }

    private sealed class Row
    {
        public long Id { get; set; }
        public string ReceiptNo { get; set; } = "";
        public DateOnly ReceiptDate { get; set; }
        public string Kind { get; set; } = "";
        public string Direction { get; set; } = "";
        public long PartyId { get; set; }
        public string PartyName { get; set; } = "";
        public string? PartyPhone { get; set; }
        public string Mode { get; set; } = "";
        public decimal Amount { get; set; }
        public string? Reference { get; set; }
        public string? Note { get; set; }
        public long? CorrectsId { get; set; }
        public string? CorrectsNo { get; set; }
        public long? CorrectedById { get; set; }
        public string? CorrectedByNo { get; set; }
        public decimal BalanceAfter { get; set; }
        public string? SellerName { get; set; }
        public string? SellerLegalName { get; set; }
        public string? SellerAddress { get; set; }
        public string? SellerPhone { get; set; }
        public string? SellerGstin { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public string CreatedBy { get; set; } = "";
        public int Copies { get; set; }
    }
}
