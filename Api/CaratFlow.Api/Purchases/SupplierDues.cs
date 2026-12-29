using System.Data;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Ledger;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Purchases;

/// <summary>When a debt must be paid, seen from today. The due list and the evening summary (D23) both ask here.</summary>
public static class DueWhen
{
    public const string Overdue = "OVERDUE", Soon = "SOON", Later = "LATER", NoDay = "NONE";
    /// <summary>"Soon": today and the next seven days.</summary>
    public const int SoonDays = 7;
    /// <summary>In the order they are shown.</summary>
    public static readonly IReadOnlyList<string> All = [Overdue, Soon, Later, NoDay];

    public static string Of(DateOnly? payBy, DateOnly today) => payBy switch
    {
        null => NoDay,
        { } day when day < today => Overdue,
        { } day when day <= today.AddDays(SoonDays) => Soon,
        _ => Later,
    };
}

/// <param name="Show">BILL: one row per open debt. SUPPLIER: one per supplier with the four sums. ADVANCE: suppliers holding money of ours.</param>
/// <param name="When">Only this part (see <see cref="DueWhen"/>); blank: all. Not for ADVANCE.</param>
/// <param name="Text">Part of the name, the supplier's code, or the whole phone number in any spelling.</param>
/// <param name="AllBranches">False: debts of the signed-in branch. True: of every branch.</param>
public sealed record SupplierDueRequest(string? Show, string? When, string? Text, bool? AllBranches, GridPage? Page);

/// <param name="Days">Days until it must be paid; below 0: overdue for so long. Null: no day.</param>
/// <param name="BillId">Only for a bill of this branch (D2).</param>
public sealed record SupplierDueBill(
    long EntryId, long SupplierId, string SupplierName, bool IsActive, string Kind, string? DocNo, long? BillId, string? SupplierBillNo, string BranchName,
    DateOnly? PayBy, string When, int? Days, decimal Amount, decimal Due);

/// <param name="IsActive">False: deactivated with a balance, which step 1 of D27 allowed. They must be made active again to be paid.</param>
/// <param name="FirstPayBy">The earliest day of their open debts.</param>
public sealed record SupplierDueRow(
    long SupplierId, string PartyCode, string SupplierName, string? Phone, bool IsActive, decimal Overdue, decimal Soon, decimal Later, decimal NoDay, decimal Due, DateOnly? FirstPayBy);

/// <param name="Advance">What the shop has paid them ahead, all branches together. Always above 0.</param>
public sealed record SupplierAdvanceRow(long SupplierId, string PartyCode, string SupplierName, string? Phone, bool IsActive, decimal Advance, DateOnly? LastPaid);

public sealed record SupplierDueSum(string When, int Debts, decimal Amount);

/// <param name="Sums">All four parts, also while one of them is filtered. Empty for ADVANCE.</param>
/// <param name="Total">Everything the filter found, not only the page.</param>
public sealed record SupplierDueResponse(
    DateOnly Today, IReadOnlyList<SupplierDueSum> Sums, decimal Total, IReadOnlyList<SupplierDueBill> Bills, IReadOnlyList<SupplierDueRow> Suppliers,
    IReadOnlyList<SupplierAdvanceRow> Advances);

/// <summary>One supplier with a balance, and their account.</summary>
public sealed record SupplierWithBalance(long Id, string PartyCode, string Name, string? Phone, bool IsActive, decimal Balance, SupplierRows Account);

/// <summary>
/// What is due to suppliers (D27), for <c>purchase.view</c>. As <see cref="OwingList"/>: three queries in all, never one per supplier. The
/// account is settled over ALL branches first and cut to one branch's debts afterwards: a payment made elsewhere pays this branch's bill.
/// </summary>
[Scoped]
public sealed class SupplierDues(IClientDb db, IClientContext context, TimeProvider clock)
{
    private sealed record Found(long Id, string PartyCode, string Name, string? Phone, bool IsActive, decimal Balance);

    /// <param name="advance">True: those holding an advance; false: those the shop owes. Nobody else has an open debt.</param>
    /// <param name="branchId">The branch that asks: shared suppliers and its own. Null: every supplier.</param>
    public static async Task<IReadOnlyList<SupplierWithBalance>> ReadAsync(
        bool advance, long? branchId, string? text, NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var phone = PhoneNumbers.Clean(text);
        var found = (await conn.QueryAsync<Found>(new CommandDefinition("""
            SELECT p.id AS "Id", p.party_code AS "PartyCode", p.name AS "Name", p.phone AS "Phone", p.is_active AND p.is_supplier AS "IsActive", b.balance AS "Balance"
            FROM (SELECT e.supplier_id, sum(e.amount) AS balance FROM purchase.account_entry e GROUP BY e.supplier_id
                  HAVING CASE WHEN @advance THEN sum(e.amount) < 0 ELSE sum(e.amount) > 0 END) b
            JOIN core.parties p ON p.id = b.supplier_id
            WHERE (@branchId::bigint IS NULL OR p.branch_id IS NULL OR p.branch_id = @branchId)
              AND (@text::text IS NULL OR p.name ILIKE @Like ESCAPE '\' OR upper(p.party_code) = upper(@text) OR p.phone = ANY(@Phones))
            """, new
        {
            advance, branchId, text, Like = text is null ? null : $"%{GridQuerySql.EscapeLike(text)}%",
            Phones = phone is not null && PhoneNumbers.IsValid(phone) ? PhoneNumbers.Spellings(phone) : [],
        }, tx, cancellationToken: ct))).AsList();
        var accounts = await SupplierAccounts.ReadAsync(found.Select(f => f.Id).ToList(), conn, tx, ct);
        return found.Select(f => new SupplierWithBalance(f.Id, f.PartyCode, f.Name, f.Phone, f.IsActive, f.Balance, accounts[f.Id])).ToList();
    }

    public async Task<(SupplierDueResponse Response, PaginationMeta Meta)> QueryAsync(SupplierDueRequest r, CancellationToken ct)
    {
        var show = FieldErrors.Clean(r.Show)?.ToUpperInvariant() ?? "BILL";
        var when = FieldErrors.Clean(r.When)?.ToUpperInvariant();
        var errors = new FieldErrors();
        if (show is not ("BILL" or "SUPPLIER" or "ADVANCE")) errors.Add(MessageCodes.ValidationError, "show");
        if (when is not null && !DueWhen.All.Contains(when)) errors.Add(MessageCodes.ValidationError, "when");
        errors.ThrowIfAny();

        var today = clock.TodayIst();
        IReadOnlyList<SupplierWithBalance> suppliers;
        await using (var conn = await db.OpenAsync(ct))
        {
            // One snapshot: a payment saved between the queries is in all of them or in none.
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            suppliers = await ReadAsync(show == "ADVANCE", context.BranchId, FieldErrors.Clean(r.Text), conn, tx, ct);
            await tx.CommitAsync(ct);
        }

        if (show == "ADVANCE")
        {
            var advances = suppliers.Select(s => new SupplierAdvanceRow(s.Id, s.PartyCode, s.Name, s.Phone, s.IsActive, -s.Balance,
                    s.Account.Rows.LastOrDefault(e => e is { Kind: SupplierEntryKinds.Payment, CorrectsId: null } && !s.Account.TakenBack.Contains(e.Id))?.BusinessDay))
                .OrderByDescending(a => a.Advance).ThenBy(a => a.SupplierId).ToList();
            return Answer(advances, [], a => a.Advance, page => new([], [], page));
        }

        var debts = suppliers.SelectMany(s => s.Account.OpenDebts(context.BranchId, r.AllBranches == true ? null : context.BranchId)
            .Select(d => (Supplier: s, Row: new SupplierDueBill(d.EntryId, s.Id, s.Name, s.IsActive, d.Kind, d.DocNo, d.BillId, d.SupplierBillNo, d.BranchName,
                d.PayBy, DueWhen.Of(d.PayBy, today), d.PayBy is { } day ? day.DayNumber - today.DayNumber : null, d.Amount, d.Due)))).ToList();
        var sums = DueWhen.All.Select(w => new SupplierDueSum(w, debts.Count(d => d.Row.When == w), debts.Where(d => d.Row.When == w).Sum(d => d.Row.Due))).ToList();
        var wanted = debts.Where(d => when is null || d.Row.When == when);

        if (show == "BILL")
        {
            var bills = wanted.Select(d => d.Row).OrderBy(b => b.PayBy ?? DateOnly.MaxValue).ThenBy(b => b.SupplierName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.EntryId).ToList();
            return Answer(bills, sums, b => b.Due, page => new(page, [], []));
        }
        var rows = wanted.GroupBy(d => d.Supplier.Id).Select(g =>
            {
                var s = g.First().Supplier;
                decimal Of(string part) => g.Where(d => d.Row.When == part).Sum(d => d.Row.Due);
                return new SupplierDueRow(s.Id, s.PartyCode, s.Name, s.Phone, s.IsActive, Of(DueWhen.Overdue), Of(DueWhen.Soon), Of(DueWhen.Later), Of(DueWhen.NoDay),
                    g.Sum(d => d.Row.Due), g.Min(d => d.Row.PayBy));
            })
            .OrderBy(x => x.FirstPayBy ?? DateOnly.MaxValue).ThenByDescending(x => x.Due).ThenBy(x => x.SupplierId).ToList();
        return Answer(rows, sums, x => x.Due, page => new([], page, []));

        (SupplierDueResponse, PaginationMeta) Answer<T>(List<T> all, IReadOnlyList<SupplierDueSum> parts, Func<T, decimal> amount, Func<IReadOnlyList<T>, Lists> lists)
        {
            var size = Math.Clamp(r.Page?.Size ?? GridQuerySql.DefaultPageSize, 1, GridQuerySql.MaxPageSize);
            var index = Math.Clamp(r.Page?.Index ?? 0, 0, all.Count / size);
            var page = new PagedResult<T>(all.Skip(index * size).Take(size).ToList(), all.Count, index, size);
            var (bills, bySupplier, advances) = lists(page.Rows);
            return (new SupplierDueResponse(today, parts, all.Sum(amount), bills, bySupplier, advances), page.Meta);
        }
    }

    private sealed record Lists(IReadOnlyList<SupplierDueBill> Bills, IReadOnlyList<SupplierDueRow> Suppliers, IReadOnlyList<SupplierAdvanceRow> Advances);
}
