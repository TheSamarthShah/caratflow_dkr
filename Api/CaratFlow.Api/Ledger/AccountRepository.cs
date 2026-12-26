using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Validation;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Ledger;

/// <summary>
/// The SQL of <c>ledger.account_entry</c> (D24). An account is one customer's in EVERY branch, a deliberate exception to D2:
/// callers decide which customers a branch may see and what they show of another branch's documents.
/// </summary>
public static class AccountRepository
{
    /// <summary>
    /// Locks the customer's row and reads it as it is NOW. Everything that changes an account takes this lock first, so two
    /// counters can't pass a limit together. FOR NO KEY UPDATE: it stops other account writers and a save of the customer
    /// (who may be changing the limit), but not the foreign-key check of a bill being held for the same customer.
    /// Its place in the lock order: draft or bill, branch, CUSTOMER, cash locks, tags, number series (D18, D24).
    /// </summary>
    public static Task<LockedParty?> LockPartyAsync(long partyId, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.QuerySingleOrDefaultAsync<LockedParty>(new CommandDefinition("""
            SELECT id AS "Id", branch_id AS "BranchId", name AS "Name", phone AS "Phone", is_active AS "IsActive",
                   is_customer AS "IsCustomer", credit_limit_inr AS "CreditLimitInr"
            FROM core.parties WHERE id = @Id FOR NO KEY UPDATE
            """, new { Id = partyId }, scope.Transaction, cancellationToken: ct));

    public static Task<decimal> BalanceAsync(long partyId, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        conn.ExecuteScalarAsync<decimal>(new CommandDefinition(
            "SELECT COALESCE(sum(amount), 0) FROM ledger.account_entry WHERE party_id = @Id", new { Id = partyId }, tx, cancellationToken: ct));

    /// <summary>All rows and named money of these customers: two queries, however many customers.</summary>
    /// <param name="withCash">Also reads the cash paid at the counter (section 186); the lists don't need it.</param>
    public static async Task<IReadOnlyDictionary<long, AccountRows>> ReadAsync(
        IReadOnlyCollection<long> partyIds, bool withCash, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        if (partyIds.Count == 0) return new Dictionary<long, AccountRows>();
        var parameters = new { Parties = partyIds.ToArray() };
        var cash = withCash
            ? "CASE WHEN e.kind = 'BILL' THEN (SELECT COALESCE(sum(p.amount), 0) FROM sales.invoice_payment p WHERE p.invoice_id = e.invoice_id AND p.mode = 'CASH') ELSE 0 END"
            : "0::numeric";
        var rows = await conn.QueryAsync<EntryRow>(new CommandDefinition($"""
            SELECT e.id AS "Id", e.party_id AS "PartyId", e.branch_id AS "BranchId", b.name AS "BranchName", e.business_day AS "BusinessDay",
                   e.kind AS "Kind", e.amount AS "Amount", e.invoice_id AS "InvoiceId", e.receipt_id AS "ReceiptId",
                   e.corrects_id AS "CorrectsId", e.owed_since AS "OwedSince", COALESCE(e.note, r.note) AS "Note",
                   e.created_at AS "CreatedAt", e.created_by AS "CreatedBy", COALESCE(i.invoice_no, r.receipt_no) AS "DocNo",
                   r.mode AS "Mode", e.cash_part AS "CashPart", {cash} AS "CounterCash"
            FROM ledger.account_entry e
            JOIN core.branches b ON b.id = e.branch_id
            LEFT JOIN sales.invoice i ON i.id = e.invoice_id
            LEFT JOIN ledger.receipt r ON r.id = e.receipt_id
            WHERE e.party_id = ANY(@Parties)
            ORDER BY e.party_id, e.id
            """, parameters, tx, cancellationToken: ct));
        var named = await conn.QueryAsync<(long PartyId, long ReceiptId, long EntryId, decimal Amount)>(new CommandDefinition("""
            SELECT r.party_id, rb.receipt_id, rb.entry_id, rb.amount
            FROM ledger.receipt r JOIN ledger.receipt_bill rb ON rb.receipt_id = r.id
            WHERE r.party_id = ANY(@Parties)
            """, parameters, tx, cancellationToken: ct));

        var namedOf = named.ToLookup(n => n.PartyId, n => new NamedMoney(n.ReceiptId, n.EntryId, n.Amount));
        return rows.GroupBy(r => r.PartyId).ToDictionary(g => g.Key, g => new AccountRows(g.ToList(), namedOf[g.Key].ToList()));
    }

    public static async Task<AccountRows> ReadOneAsync(long partyId, bool withCash, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct) =>
        (await ReadAsync([partyId], withCash, conn, tx, ct)).GetValueOrDefault(partyId) ?? new AccountRows([], []);

    /// <summary>One row, in the transaction that writes its document. Who and when are set by the database (migration 124).</summary>
    public static Task<long> InsertAsync(EntryRow e, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO ledger.account_entry (party_id, branch_id, business_day, kind, amount, invoice_id, receipt_id, corrects_id, owed_since, note, cash_part)
            VALUES (@PartyId, @BranchId, @BusinessDay, @Kind, @Amount, @InvoiceId, @ReceiptId, @CorrectsId, @OwedSince, @Note, @CashPart)
            RETURNING id
            """, new
        {
            e.PartyId, e.BranchId, e.BusinessDay, e.Kind, e.Amount, e.InvoiceId, e.ReceiptId, e.CorrectsId, e.OwedSince, e.Note, e.CashPart,
        }, scope.Transaction, cancellationToken: ct));

    /// <summary>
    /// Other customer records with this phone, in any spelling, each with what it owes: two records mean two limits.
    /// A record of another branch is told without its name (D2).
    /// </summary>
    public static async Task<IReadOnlyList<SamePhoneParty>> SamePhoneAsync(
        long partyId, string? phone, long branchId, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(phone)) return [];
        return (await conn.QueryAsync<SamePhoneParty>(new CommandDefinition("""
            SELECT CASE WHEN p.branch_id IS NULL OR p.branch_id = @Branch THEN p.name END AS "Name",
                   CASE WHEN p.branch_id IS NULL OR p.branch_id = @Branch THEN p.party_code END::varchar AS "PartyCode",
                   (SELECT COALESCE(sum(e.amount), 0) FROM ledger.account_entry e WHERE e.party_id = p.id) AS "Balance"
            FROM core.parties p
            WHERE p.id <> @Id AND p.is_customer AND p.phone = ANY(@Phones)
            ORDER BY 3 DESC, p.id LIMIT 5
            """, new { Id = partyId, Branch = branchId, Phones = PhoneNumbers.Spellings(phone) }, tx, cancellationToken: ct))).AsList();
    }
}

/// <summary>What <see cref="AccountSettler"/> needs of one customer.</summary>
public sealed record AccountRows(IReadOnlyList<EntryRow> Rows, IReadOnlyList<NamedMoney> Named)
{
    public AccountState Settle() => AccountSettler.Settle(Rows, Named);
    /// <summary>As if <paramref name="next"/> were written now, after every stored row.</summary>
    public AccountState SettleWith(EntryRow next, IReadOnlyCollection<NamedMoney>? named = null)
    {
        next.Id = long.MaxValue;
        return AccountSettler.Settle([.. Rows, next], [.. Named, .. named ?? []]);
    }
}
