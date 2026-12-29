using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Ledger;
using CaratFlow.Api.Purchases;
using Npgsql;

namespace CaratFlow.Api.Core.Parties;


/// <summary>
/// Party master rules. The server is the source of truth: it normalises (codes upper-case, GSTIN state),
/// validates everything the UI validates and more, keeps branch isolation (D2), encrypts PAN (D7) and
/// never hard-deletes (D12: a party is deactivated with is_active).
/// </summary>
[Scoped]
public sealed partial class PartyService(
    PartyRepository repository,
    TransactionRunner transactions,
    IClientContext context,
    IPanProtector pans,
    IUserAccessService access)
{
    public Task<PagedResult<PartyListItem>> ListAsync(GridQueryRequest query, CancellationToken ct) =>
        repository.ListAsync(query, context.BranchId, ct);

    public async Task<PartyDto> GetAsync(long id, CancellationToken ct)
    {
        var party = await repository.GetVisibleAsync(id, context.BranchId, scope: null, ct);
        if (party is null) AppErrors.NotFound(MessageCodes.PartyNotFound, new { Id = id });
        return ToDto(party);
    }

    /// <summary>
    /// One party per call: the master screen saves one record. Delete is refused (deactivate instead).
    /// Runs in one transaction, so the duplicate-code check and the insert can't be split by another save.
    /// </summary>
    public async Task<MasterSaveResponse<long>> SaveAsync(SaveObj<PartySaveItem> changes, CancellationToken ct)
    {
        if (changes.Delete.Count > 0) AppErrors.BusinessRule(MessageCodes.MasterDeleteNotAllowed);
        if (changes.Add.Count + changes.Update.Count != 1) AppErrors.Validation(MessageCodes.ValidationError, field: "changes");

        var isAdd = changes.Add.Count == 1;
        var item = isAdd ? changes.Add[0] : changes.Update[0];
        if (!isAdd && (item.Id is null || item.RowVersion is null)) AppErrors.Validation(MessageCodes.ValidationError, field: "rowVersion");

        var party = Normalize(item);
        Validate(party, item, isAdd);
        var clientCode = (await context.GetClientAsync(ct)).Code;

        try
        {
            return await transactions.ExecuteAsync(async (scope, token) =>
            {
                if (isAdd)
                {
                    if (await repository.CodeExistsAsync(party.PartyCode, scope, token))
                        AppErrors.Validation(MessageCodes.PartyCodeExists, field: "partyCode", new { code = party.PartyCode });
                    party.BranchId = null; // D12: new parties are shared by every branch
                    await RequireFieldRightsAsync(party, existing: null, token);
                    ApplyPan(party, item, clientCode, existing: null);
                }
                else
                {
                    var existing = await repository.GetVisibleAsync(item.Id!.Value, context.BranchId, scope: null, token);
                    if (existing is null) AppErrors.NotFound(MessageCodes.PartyNotFound, new { Id = item.Id });
                    party.Id = existing.Id;
                    party.PartyCode = existing.PartyCode; // locked after create, whatever the client sent
                    party.IsActive = item.IsActive ?? existing.IsActive;
                    await RequireFieldRightsAsync(party, existing, token);
                    if (existing.IsActive && !party.IsActive) await RefuseWithBalanceAsync(party.Id, scope, token);
                    if (existing.IsSupplier && !(party.IsActive && party.IsSupplier))
                        await RefuseUnsettledSupplierAsync(party.Id, field: party.IsSupplier ? "isActive" : "isSupplier", scope, token);
                    ApplyPan(party, item, clientCode, existing);
                }

                var saveObj = new SaveObj<Party>();
                (isAdd ? saveObj.Add : saveObj.Update).Add(party);
                var result = await repository.SaveAsync(saveObj, scope, token);
                return new MasterSaveResponse<long>(
                    result.InsertedKeys,
                    (result.RowVersions ?? new Dictionary<long, int>()).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value));
            }, ct);
        }
        // Two counters adding the same code at the same moment: the check above passed for both, the UNIQUE
        // index stops the second. Same INLINE message as the check, not a generic "duplicate record".
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName?.Contains("party_code") == true)
        {
            AppErrors.Validation(MessageCodes.PartyCodeExists, field: "partyCode", new { code = party.PartyCode });
            throw; // unreachable: AppErrors throws
        }
    }

    /// <summary>
    /// Field-level rights on top of "parties.edit" (checked by the endpoint). Compared with the STORED row, so
    /// a cashier may save a party whose limits a manager set, as long as the limits come back unchanged; on add,
    /// any non-zero limit counts as setting one. Refused with 403 naming the field, never silently kept.
    /// </summary>
    private async Task RequireFieldRightsAsync(Party party, Party? existing, CancellationToken ct)
    {
        if (party.CreditLimitInr != (existing?.CreditLimitInr ?? 0m))
            await access.RequireAsync(Permissions.PartiesEditLimits, field: "creditLimitInr", ct);
        if (party.MetalLimitGrams != (existing?.MetalLimitGrams ?? 0m))
            await access.RequireAsync(Permissions.PartiesEditLimits, field: "metalLimitGrams", ct);
        if (party.IsActive != (existing?.IsActive ?? true))
            await access.RequireAsync(Permissions.PartiesDeactivate, field: "isActive", ct);
    }

    /// <summary>
    /// A customer who owes money, or whose money the shop holds, stays active (D24): deactivated they would vanish from the
    /// receipt screen. Under the customer's lock, so no bill or receipt slips in before the save.
    /// </summary>
    private static async Task RefuseWithBalanceAsync(long partyId, ClientWriteScope scope, CancellationToken ct)
    {
        await AccountRepository.LockPartyAsync(partyId, scope, ct);
        var balance = await AccountRepository.BalanceAsync(partyId, scope.Connection, scope.Transaction, ct);
        if (balance != 0) AppErrors.Validation(MessageCodes.PartyHasBalance, field: "isActive", new { balance });
    }

    /// <summary>
    /// The same for what the shop owes a supplier, or has paid them ahead (D27): deactivated, or no supplier any more, nobody could pay
    /// them. Payments, bills and cancels take this lock too. The message has no amount: a cashier edits parties, but may not see purchases.
    /// </summary>
    private static async Task RefuseUnsettledSupplierAsync(long partyId, string field, ClientWriteScope scope, CancellationToken ct)
    {
        await AccountRepository.LockPartyAsync(partyId, scope, ct);
        if (await SupplierAccounts.BalanceAsync(partyId, scope.Connection, scope.Transaction, ct) != 0)
            AppErrors.Validation(MessageCodes.SupplierNotSettled, field: field);
    }

    /// <summary>
    /// PAN only through IPanProtector (D7). Unchanged → keep the stored ciphertext. A new value → encrypt.
    /// The row_version check makes "keep" safe: if someone changed the PAN meanwhile, this update conflicts.
    /// </summary>
    private void ApplyPan(Party party, PartySaveItem item, string clientCode, Party? existing)
    {
        if (!item.PanChanged)
        {
            party.PanEnc = existing?.PanEnc;
            party.PanHmac = existing?.PanHmac;
            party.PanLast4 = existing?.PanLast4;
            return;
        }
        if (string.IsNullOrWhiteSpace(item.Pan))
        {
            party.PanEnc = party.PanHmac = null;
            party.PanLast4 = null;
            return;
        }
        var protectedPan = pans.Protect(clientCode, item.Pan); // 422 PAN_INVALID (field pan) when malformed
        party.PanEnc = protectedPan.Ciphertext;
        party.PanHmac = protectedPan.Hmac;
        party.PanLast4 = protectedPan.Last4;
    }

    private static Party Normalize(PartySaveItem i) => new()
    {
        Id = i.Id ?? 0,
        PartyCode = FieldErrors.Clean(i.PartyCode)?.ToUpperInvariant() ?? "",
        Name = FieldErrors.Clean(i.Name) ?? "",
        TradeName = FieldErrors.Clean(i.TradeName),
        Phone = PhoneNumbers.Clean(i.Phone),
        AltPhone = PhoneNumbers.Clean(i.AltPhone),
        Email = FieldErrors.Clean(i.Email)?.ToLowerInvariant(),
        Address = FieldErrors.Clean(i.Address),
        City = FieldErrors.Clean(i.City),
        StateCode = FieldErrors.Clean(i.StateCode),
        IsCustomer = i.IsCustomer,
        IsSupplier = i.IsSupplier,
        IsLabour = i.IsLabour,
        IsHallmarkCenter = i.IsHallmarkCenter,
        Gstin = FieldErrors.Clean(i.Gstin)?.ToUpperInvariant(),
        CreditLimitInr = i.CreditLimitInr ?? 0,
        MetalLimitGrams = i.MetalLimitGrams ?? 0,
        IsActive = i.IsActive ?? true,
        RowVersion = i.RowVersion,
    };

    private static void Validate(Party p, PartySaveItem raw, bool isAdd)
    {
        var errors = new FieldErrors();
        if (isAdd)
        {
            errors.Required("partyCode", p.PartyCode);
            errors.MaxLength("partyCode", p.PartyCode, 30);
            if (p.PartyCode.Length > 0 && !CodePattern().IsMatch(p.PartyCode)) errors.Add(MessageCodes.CodeInvalid, "partyCode");
        }
        errors.Required("name", p.Name);
        errors.MaxLength("name", p.Name, 200);
        errors.MaxLength("tradeName", p.TradeName, 200);
        errors.MaxLength("email", p.Email, 150);
        errors.MaxLength("city", p.City, 100);
        if (p.Phone is not null && !PhoneNumbers.IsValid(p.Phone)) errors.Add(MessageCodes.PhoneInvalid, "phone");
        if (p.AltPhone is not null && !PhoneNumbers.IsValid(p.AltPhone)) errors.Add(MessageCodes.PhoneInvalid, "altPhone");
        if (p.Email is not null && !EmailPattern().IsMatch(p.Email)) errors.Add(MessageCodes.EmailInvalid, "email");
        if (!(p.IsCustomer || p.IsSupplier || p.IsLabour || p.IsHallmarkCenter)) errors.Add(MessageCodes.PartyRoleRequired, "isCustomer");

        // GST: the first two digits of a GSTIN ARE the state code. Fill it in, or refuse a contradiction
        // (a wrong state decides CGST+SGST vs IGST on every bill to this party).
        if (p.Gstin is not null)
        {
            if (!Gstin.IsValid(p.Gstin)) errors.Add(MessageCodes.GstinInvalid, "gstin");
            else if (p.StateCode is null) p.StateCode = Gstin.StateOf(p.Gstin);
            else if (Gstin.ContradictsState(p.Gstin, p.StateCode)) errors.Add(MessageCodes.GstinStateMismatch, "stateCode", new { state = Gstin.StateOf(p.Gstin) });
        }
        if (p.StateCode is not null && !StateCodes.IsValid(p.StateCode)) errors.Add(MessageCodes.StateCodeInvalid, "stateCode");

        errors.Decimal("creditLimitInr", raw.CreditLimitInr, precision: 14, scale: 2);
        errors.Decimal("metalLimitGrams", raw.MetalLimitGrams, precision: 12, scale: 3);
        errors.ThrowIfAny();
    }

    private static PartyDto ToDto(Party p) => new(
        p.Id, p.PartyCode, p.Name, p.TradeName, p.Phone, p.AltPhone, p.Email, p.Address, p.City, p.StateCode,
        p.IsCustomer, p.IsSupplier, p.IsLabour, p.IsHallmarkCenter, p.Gstin, p.PanLast4,
        p.CreditLimitInr, p.MetalLimitGrams, p.IsActive, p.RowVersion ?? 1);

    // [GeneratedRegex]: the regex is compiled to C# at build time (source generator), no runtime parsing.
    [GeneratedRegex("^[A-Z0-9][A-Z0-9/_-]*$")]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();
}
