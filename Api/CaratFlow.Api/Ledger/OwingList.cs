using System.Data;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Dapper;

namespace CaratFlow.Api.Ledger;

/// <param name="Text">Part of the name, the customer's code, or the whole phone number in any spelling. Blank: everyone.</param>
/// <param name="MinDays">Only customers whose oldest open debt, or whose credit, is at least this old.</param>
/// <param name="Credit">True: the customers the SHOP owes, whose credit it holds. Otherwise those who owe the shop.</param>
public sealed record OwingRequest(string? Text, int? MinDays, GridPage? Page, bool? Credit = null);

/// <param name="Owes">What they owe; in the list of credits, what the shop holds for them. Always above 0.</param>
/// <param name="Since">Since when: the oldest debt that is not paid yet, or the credit.</param>
/// <param name="LastPaid">The last receipt that was not taken back; null: never paid anything since.</param>
public sealed record OwingRow(long PartyId, string PartyCode, string Name, string? Phone, decimal Owes, DateOnly Since, int Days, DateOnly? LastPaid);

/// <param name="Total">What all customers of this filter owe (or have as credit) together, not only the page.</param>
public sealed record OwingResponse(IReadOnlyList<OwingRow> Rows, int Customers, decimal Total, DateOnly Today);

/// <summary>
/// Everyone who owes money, or everyone with credit, oldest first (D24): <c>udhaar.list</c> only. Three queries in all, never one per customer: the
/// balances, then the rows and the named money of those who owe. Which debt is the oldest OPEN one is worked out by
/// <see cref="AccountSettler"/>, so the order needs everyone's account; the page is cut afterwards.
/// </summary>
[Scoped]
public sealed class OwingList(IClientDb db, IClientContext context, TimeProvider clock)
{
    private sealed record Owing(long Id, string PartyCode, string Name, string? Phone, decimal Balance);

    public async Task<(OwingResponse Response, PaginationMeta Meta)> QueryAsync(OwingRequest request, CancellationToken ct)
    {
        var today = clock.TodayIst();
        var text = FieldErrors.Clean(request.Text);
        var phone = PhoneNumbers.Clean(text);
        var credit = request.Credit == true;
        await using var conn = await db.OpenAsync(ct);
        // One snapshot: a receipt saved between the queries is in all of them or in none.
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        // The customers this branch may see (D2): shared ones and its own. Their account is of every branch.
        var owing = (await conn.QueryAsync<Owing>(new CommandDefinition("""
            SELECT p.id AS "Id", p.party_code AS "PartyCode", p.name AS "Name", p.phone AS "Phone", b.balance AS "Balance"
            FROM (SELECT e.party_id, sum(e.amount) AS balance FROM ledger.account_entry e GROUP BY e.party_id
                  HAVING CASE WHEN @Credit THEN sum(e.amount) < 0 ELSE sum(e.amount) > 0 END) b
            JOIN core.parties p ON p.id = b.party_id
            WHERE (p.branch_id IS NULL OR p.branch_id = @Branch)
              AND (@Text::text IS NULL OR p.name ILIKE @Like ESCAPE '\' OR upper(p.party_code) = upper(@Text) OR p.phone = ANY(@Phones))
            """, new
        {
            Credit = credit, Branch = context.BranchId, Text = text, Like = text is null ? null : $"%{GridQuerySql.EscapeLike(text)}%",
            Phones = phone is not null && PhoneNumbers.IsValid(phone) ? PhoneNumbers.Spellings(phone) : [],
        }, tx, cancellationToken: ct))).AsList();
        var accounts = await AccountRepository.ReadAsync(owing.Select(o => o.Id).ToList(), withCash: false, conn, tx, ct);
        await tx.CommitAsync(ct);

        var rows = owing.Select(o =>
            {
                var account = accounts[o.Id];
                var since = credit ? AccountSettler.CreditSince(account.Rows)!.Value // a balance below 0 always began somewhere
                    : account.Settle().Open.First().Entry.Since; // a balance above 0 always has an open debt
                var takenBack = account.Rows.Where(r => r.CorrectsId is not null).Select(r => r.CorrectsId!.Value).ToHashSet();
                var paid = account.Rows.LastOrDefault(r => r is { Kind: EntryKinds.Receipt, CorrectsId: null } && !takenBack.Contains(r.Id));
                return new OwingRow(o.Id, o.PartyCode, o.Name, o.Phone, Math.Abs(o.Balance), since, today.DayNumber - since.DayNumber, paid?.BusinessDay);
            })
            .Where(r => request.MinDays is not { } min || r.Days >= min)
            .OrderBy(r => r.Since).ThenByDescending(r => r.Owes).ThenBy(r => r.PartyId)
            .ToList();

        var size = Math.Clamp(request.Page?.Size ?? GridQuerySql.DefaultPageSize, 1, GridQuerySql.MaxPageSize);
        var index = Math.Clamp(request.Page?.Index ?? 0, 0, rows.Count / size);
        var page = new PagedResult<OwingRow>(rows.Skip(index * size).Take(size).ToList(), rows.Count, index, size);
        return (new OwingResponse(page.Rows, rows.Count, rows.Sum(r => r.Owes), today), page.Meta);
    }
}
