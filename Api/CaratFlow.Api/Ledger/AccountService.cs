using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Core.Parties;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Ledger;

/// <summary>A customer's account (D24): what a bill puts on it, and what the screens show of it.</summary>
[Scoped]
public sealed class AccountService(PartyRepository parties, IClientDb db, IClientContext context, BillingSettings settings, TimeProvider clock)
{
    /// <summary>
    /// The rest of a bill goes on udhaar: checks the limit and the cash of this one bill, then writes its account row, in the
    /// post's transaction. The caller holds the customer's lock, so the balance can't move between the check and the row.
    /// </summary>
    /// <param name="counterCash">Cash paid on this bill now.</param>
    public async Task ChargeBillAsync(
        long invoiceId, LockedParty party, decimal rest, decimal counterCash, DateOnly day, ClientWriteScope scope, CancellationToken ct)
    {
        var account = await AccountRepository.ReadOneAsync(party.Id, withCash: true, scope.Connection, scope.Transaction, ct);
        var row = new EntryRow
        {
            PartyId = party.Id, BranchId = context.BranchId, BusinessDay = day, Kind = EntryKinds.Bill, Amount = rest,
            InvoiceId = invoiceId, CounterCash = counterCash,
        };
        var after = account.SettleWith(row);

        var errors = new List<AppErrorDetail>();
        // No override: whoever may raise the limit does that first (parties.editLimits), and the history shows it. A customer
        // with credit and limit 0 may use the credit: the balance after the bill is what counts.
        if (after.Balance > party.CreditLimitInr)
        {
            errors.Add(AppErrors.Detail(MessageCodes.UdhaarOverLimit, "payments", new
            {
                owes = after.Balance - rest, rest, after = after.Balance, limit = party.CreditLimitInr, over = after.Balance - party.CreditLimitInr,
            }));
        }
        // Credit that came as cash and pays this bill now is cash for this bill, whatever day it came (section 186).
        var cash = after.Debts.Single(d => ReferenceEquals(d.Entry, row)).Cash;
        if (CashLimitCheck.OneBill(before: 0, cash, billNo: null, settings.Compliance) is { } problem) errors.Add(problem);
        if (errors.Count > 0) AppErrors.ValidationMany(errors);

        await AccountRepository.InsertAsync(row, scope, ct);
    }

    public async Task<AccountBrief> BriefAsync(long partyId, CancellationToken ct)
    {
        var party = await VisibleAsync(partyId, ct);
        await using var conn = await db.OpenAsync(ct);
        var state = (await AccountRepository.ReadOneAsync(partyId, withCash: false, conn, null, ct)).Settle();
        return new AccountBrief(partyId, state.Balance, party.CreditLimitInr, state.Open.FirstOrDefault()?.Entry.Since,
            await AccountRepository.SamePhoneAsync(partyId, party.Phone, context.BranchId, conn, null, ct));
    }

    public async Task<AccountDto> GetAsync(long partyId, CancellationToken ct)
    {
        var party = await VisibleAsync(partyId, ct);
        await using var conn = await db.OpenAsync(ct);
        var account = await AccountRepository.ReadOneAsync(partyId, withCash: false, conn, null, ct);
        var state = account.Settle();
        var today = clock.TodayIst();
        var correctedBy = account.Rows.Where(r => r.CorrectsId is not null).ToDictionary(r => r.CorrectsId!.Value, r => r.Id);

        var balance = 0m;
        var lines = account.Rows.Select(r =>
        {
            balance += r.Amount;
            var ours = r.BranchId == context.BranchId;
            return new AccountLine(r.Id, r.BusinessDay, r.Kind, r.DocNo, r.Mode, r.BranchName, r.Amount, balance,
                ours ? r.InvoiceId : null, ours ? r.ReceiptId : null, r.CorrectsId,
                correctedBy.TryGetValue(r.Id, out var by) ? by : null, r.OwedSince, r.Note, r.CreatedAt, r.CreatedBy);
        }).ToList();

        return new AccountDto(party.Id, party.PartyCode, party.Name, party.Phone, party.Address, party.CreditLimitInr, state.Balance, today,
            lines, OpenDebts(state, today), await AccountRepository.SamePhoneAsync(partyId, party.Phone, context.BranchId, conn, null, ct));
    }

    public static IReadOnlyList<OpenDebt> OpenDebts(AccountState state, DateOnly today) =>
        state.Open.Select(d => new OpenDebt(d.Entry.Id, d.Entry.Kind, d.Entry.DocNo, d.Entry.BranchName, d.Entry.Since,
            today.DayNumber - d.Entry.Since.DayNumber, d.Entry.Amount, d.Due)).ToList();

    /// <summary>The customers this branch may see: shared ones and its own (D2). Also an inactive one: it may still have a history.</summary>
    private async Task<Party> VisibleAsync(long partyId, CancellationToken ct)
    {
        var party = await parties.GetVisibleAsync(partyId, context.BranchId, scope: null, ct);
        if (party is null) AppErrors.NotFound(MessageCodes.PartyNotFound, new { Id = partyId });
        return party;
    }
}
