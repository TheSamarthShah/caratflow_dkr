using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;

namespace CaratFlow.Api.Ledger;

/// <summary>
/// What a customer owed, or had as an advance, before the shop used CaratFlow (D24): one valid row per customer, by OWNER or
/// ADMIN. A wrong one is taken back by its opposite and entered again. It may be above the credit limit: the debt exists.
/// No save key: only one can be valid, so a repeat after a lost answer finds its own row.
/// </summary>
[Scoped]
public sealed class OpeningService(AccountService accounts, TransactionRunner transactions, IClientContext context, TimeProvider clock)
{
    public async Task<AccountDto> SaveAsync(long partyId, OpeningRequest request, CancellationToken ct)
    {
        var today = clock.TodayIst();
        var errors = new FieldErrors();
        var note = FieldErrors.Clean(request.Note);
        if (request.Owes is null) errors.Add(MessageCodes.FieldRequired, "owes");
        if (request.Amount is null) errors.Add(MessageCodes.FieldRequired, "amount");
        else if (request.Amount <= 0) errors.Add(MessageCodes.ValueMustBePositive, "amount");
        else errors.Decimal("amount", request.Amount, 14, 2);
        if (request.Since is null) errors.Add(MessageCodes.FieldRequired, "since");
        else if (request.Since > today || request.Since < today.AddYears(-30)) errors.Add(MessageCodes.ValidationError, "since");
        // An advance: how much of it was cash must be said, 0 included, because it counts for the cash limit (section 186).
        if (request.Owes == false && request.Cash is null) errors.Add(MessageCodes.FieldRequired, "cash");
        else if (request.Cash < 0 || (request.Owes == true && request.Cash > 0)) errors.Add(MessageCodes.ValidationError, "cash");
        else if (request.Cash > request.Amount) errors.Add(MessageCodes.OpeningCashTooMuch, "cash", new { amount = request.Amount });
        else errors.Decimal("cash", request.Cash, 14, 2);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();
        var cash = request.Cash ?? 0m;
        var amount = request.Owes == true ? request.Amount!.Value : -request.Amount!.Value;

        await transactions.ExecuteAsync(async (scope, token) =>
        {
            var party = await AccountRepository.LockPartyAsync(partyId, scope, token);
            if (party is not { IsActive: true, IsCustomer: true } || (party.BranchId is { } owner && owner != context.BranchId))
                AppErrors.NotFound(MessageCodes.PartyNotFound, new { Id = partyId });
            var rows = (await AccountRepository.ReadOneAsync(partyId, withCash: false, scope.Connection, scope.Transaction, token)).Rows;
            if (rows.FirstOrDefault(r => r is { Kind: EntryKinds.Opening, CorrectsId: null } && rows.All(c => c.CorrectsId != r.Id)) is { } valid)
            {
                if (valid.Amount == amount && valid.CashPart == cash && valid.OwedSince == request.Since && valid.Note == note && valid.CreatedBy == context.UserId) return;
                AppErrors.Conflict(MessageCodes.OpeningExists);
            }
            await AccountRepository.InsertAsync(new EntryRow
            {
                PartyId = partyId, BranchId = context.BranchId, BusinessDay = today, Kind = EntryKinds.Opening, Amount = amount,
                OwedSince = request.Since, Note = note, CashPart = cash,
            }, scope, token);
        }, ct);
        return await accounts.GetAsync(partyId, ct);
    }

    public async Task<AccountDto> CorrectAsync(long partyId, CorrectOpeningRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        var note = FieldErrors.Clean(request.Note);
        errors.Required("note", note);
        errors.MaxLength("note", note, 200);
        errors.ThrowIfAny();

        await transactions.ExecuteAsync(async (scope, token) =>
        {
            var party = await AccountRepository.LockPartyAsync(partyId, scope, token);
            if (party is null || (party.BranchId is { } owner && owner != context.BranchId)) AppErrors.NotFound(MessageCodes.PartyNotFound, new { Id = partyId });
            var rows = (await AccountRepository.ReadOneAsync(partyId, withCash: false, scope.Connection, scope.Transaction, token)).Rows;
            var valid = rows.FirstOrDefault(r => r is { Kind: EntryKinds.Opening, CorrectsId: null } && rows.All(c => c.CorrectsId != r.Id));
            if (valid is null)
            {
                // Taken back before: by this user with this note is a repeat after a lost answer, anything else is told.
                if (rows.LastOrDefault(r => r.Kind == EntryKinds.Opening) is { } last && last.Note == note && last.CreatedBy == context.UserId) return;
                AppErrors.Conflict(MessageCodes.ReceiptAlreadyCorrected);
            }
            await AccountRepository.InsertAsync(new EntryRow
            {
                PartyId = partyId, BranchId = context.BranchId, BusinessDay = clock.TodayIst(), Kind = EntryKinds.Opening, Amount = -valid.Amount,
                CorrectsId = valid.Id, Note = note,
            }, scope, token);
        }, ct);
        return await accounts.GetAsync(partyId, ct);
    }
}
