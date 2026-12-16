using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Auth.Access;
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
    IUserAccess access)
{
    public Task<PagedResult<PartyListItem>> ListAsync(GridQueryRequest query, CancellationToken ct) =>
        repository.ListAsync(query, context.BranchId, ct);

    public async Task<PartyDto> GetAsync(long id, CancellationToken ct)
    {
        var party = await repository.GetVisibleAsync(id, context.BranchId, ct);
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
                    await RequireFieldPermissionsAsync(party, existing: null, token);
                    ApplyPan(party, item, clientCode, existing: null);
                }
                else
                {
                    var existing = await repository.GetVisibleAsync(item.Id!.Value, context.BranchId, token);
                    if (existing is null) AppErrors.NotFound(MessageCodes.PartyNotFound, new { Id = item.Id });
                    party.Id = existing.Id;
                    party.PartyCode = existing.PartyCode; // locked after create, whatever the client sent
                    party.IsActive = item.IsActive ?? existing.IsActive;
                    await RequireFieldPermissionsAsync(party, existing, token);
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
    /// D14: parties.edit (on the endpoint) lets a cashier add a party or fix a phone number. Limits and
    /// deactivation need more, but only when they CHANGE: the form sends the stored limits back unchanged,
    /// so an ordinary edit by a cashier passes. A new party may carry zero limits and must be active.
    /// </summary>
    private async Task RequireFieldPermissionsAsync(Party party, Party? existing, CancellationToken ct)
    {
        if (party.CreditLimitInr != (existing?.CreditLimitInr ?? 0m))
            await access.RequireAsync(Permissions.PartiesLimits, "creditLimitInr", ct);
        if (party.MetalLimitGrams != (existing?.MetalLimitGrams ?? 0m))
            await access.RequireAsync(Permissions.PartiesLimits, "metalLimitGrams", ct);
        if (party.IsActive != (existing?.IsActive ?? true))
            await access.RequireAsync(Permissions.PartiesDeactivate, "isActive", ct);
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
        Phone = CleanPhone(i.Phone),
        AltPhone = CleanPhone(i.AltPhone),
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
        if (p.Phone is not null && !PhonePattern().IsMatch(p.Phone)) errors.Add(MessageCodes.PhoneInvalid, "phone");
        if (p.AltPhone is not null && !PhonePattern().IsMatch(p.AltPhone)) errors.Add(MessageCodes.PhoneInvalid, "altPhone");
        if (p.Email is not null && !EmailPattern().IsMatch(p.Email)) errors.Add(MessageCodes.EmailInvalid, "email");
        if (!(p.IsCustomer || p.IsSupplier || p.IsLabour || p.IsHallmarkCenter)) errors.Add(MessageCodes.PartyRoleRequired, "isCustomer");

        // GST: the first two digits of a GSTIN ARE the state code. Fill it in, or refuse a contradiction
        // (a wrong state decides CGST+SGST vs IGST on every bill to this party).
        if (p.Gstin is not null)
        {
            if (!GstinPattern().IsMatch(p.Gstin)) errors.Add(MessageCodes.GstinInvalid, "gstin");
            else if (p.StateCode is null) p.StateCode = p.Gstin[..2];
            else if (p.StateCode != p.Gstin[..2]) errors.Add(MessageCodes.GstinStateMismatch, "stateCode", new { state = p.Gstin[..2] });
        }
        if (p.StateCode is not null && !StatePattern().IsMatch(p.StateCode)) errors.Add(MessageCodes.StateCodeInvalid, "stateCode");

        errors.Decimal("creditLimitInr", raw.CreditLimitInr, precision: 14, scale: 2);
        errors.Decimal("metalLimitGrams", raw.MetalLimitGrams, precision: 12, scale: 3);
        errors.ThrowIfAny();
    }

    private static string? CleanPhone(string? phone) =>
        FieldErrors.Clean(phone) is { } p ? PhoneSeparators().Replace(p, "") : null;

    private static PartyDto ToDto(Party p) => new(
        p.Id, p.PartyCode, p.Name, p.TradeName, p.Phone, p.AltPhone, p.Email, p.Address, p.City, p.StateCode,
        p.IsCustomer, p.IsSupplier, p.IsLabour, p.IsHallmarkCenter, p.Gstin, p.PanLast4,
        p.CreditLimitInr, p.MetalLimitGrams, p.IsActive, p.RowVersion ?? 1);

    // [GeneratedRegex]: the regex is compiled to C# at build time (source generator), no runtime parsing.
    [GeneratedRegex("^[A-Z0-9][A-Z0-9/_-]*$")]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"^\+?[0-9]{6,15}$")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"[\s\-()]")]
    private static partial Regex PhoneSeparators();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    /// <summary>2-digit state, 10-char PAN, entity number, 'Z', check character.</summary>
    [GeneratedRegex("^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$")]
    private static partial Regex GstinPattern();

    [GeneratedRegex("^[0-9]{2}$")]
    private static partial Regex StatePattern();
}
