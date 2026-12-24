using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Npgsql;

namespace CaratFlow.Api.Core.Branches;

/// <summary>
/// Branch master rules (D18 "Branch state and prefix"). A branch's details go on every tax invoice it posts, so the server
/// checks them here and posting checks they are complete. Never deleted (D12); deactivation is refused while something
/// still lives at the branch.
/// </summary>
[Scoped]
public sealed partial class BranchService(BranchRepository repository, TransactionRunner transactions, TimeProvider clock)
{
    public Task<PagedResult<BranchListItem>> ListAsync(GridQueryRequest query, CancellationToken ct) => repository.ListAsync(query, ct);

    public async Task<BranchDto> GetAsync(long id, CancellationToken ct)
    {
        var branch = await repository.GetAsync(id, ct);
        if (branch is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return ToDto(branch);
    }

    /// <summary>
    /// One branch per call, in one transaction that starts by locking the stored row (FOR UPDATE): the prefix lock and
    /// the deactivation checks read the bills, tags and users while no post can start or finish in between.
    /// </summary>
    public async Task<MasterSaveResponse<long>> SaveAsync(SaveObj<BranchSaveItem> changes, CancellationToken ct)
    {
        var (item, isAdd) = MasterSave.Single(changes, i => i.Id, i => i.RowVersion);
        var branch = Normalize(item);

        try
        {
            return await transactions.ExecuteAsync(async (scope, token) =>
            {
                var errors = new FieldErrors();
                Branch? stored = null;
                if (isAdd)
                {
                    branch.IsActive = item.IsActive ?? true;
                    if (await BranchRepository.CodeExistsAsync(branch.Code, scope, token))
                        errors.Add(MessageCodes.BranchCodeExists, "code", new { code = branch.Code });
                }
                else
                {
                    stored = await BranchRepository.LockAsync(item.Id!.Value, scope, token);
                    if (stored is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = item.Id });
                    branch.Id = stored.Id;
                    branch.Code = stored.Code;           // fixed after create, whatever the client sent
                    branch.StateCode = stored.StateCode; // only `client set-branch-state` changes it
                    branch.IsActive = item.IsActive ?? stored.IsActive;
                }

                Validate(branch, isAdd, errors);
                await CheckPrefixAsync(branch, stored, scope, errors, token);
                if (stored is { IsActive: true } && !branch.IsActive) await CheckDeactivationAsync(stored, scope, errors, token);
                errors.ThrowIfAny();

                var saveObj = new SaveObj<Branch>();
                (isAdd ? saveObj.Add : saveObj.Update).Add(branch);
                var result = await repository.SaveAsync(saveObj, scope, token); // row_version checked here (D4)
                return MasterSave.Response(result);
            }, ct);
        }
        // Two saves at the same moment: the pre-checks passed for both, the unique index stops the second.
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName == "ux_branches_invoice_prefix")
        {
            AppErrors.Validation(MessageCodes.InvoicePrefixExists, "invoicePrefix", new { prefix = branch.InvoicePrefix });
            throw; // unreachable
        }
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName?.Contains("code") == true)
        {
            AppErrors.Validation(MessageCodes.BranchCodeExists, "code", new { code = branch.Code });
            throw; // unreachable
        }
    }

    /// <summary>
    /// Unique, and fixed once the branch has a posted or void bill, or an estimate, in this financial year (IST): a number
    /// series must keep one look all year. Next April it may change again, before the first number of the new year.
    /// </summary>
    private async Task CheckPrefixAsync(Branch branch, Branch? stored, ClientWriteScope scope, FieldErrors errors, CancellationToken ct)
    {
        if (branch.InvoicePrefix == stored?.InvoicePrefix || errors.Has("invoicePrefix")) return;

        if (branch.InvoicePrefix is { } prefix && await BranchRepository.PrefixTakenAsync(prefix, branch.Id, scope, ct))
            errors.Add(MessageCodes.InvoicePrefixExists, "invoicePrefix", new { prefix });

        var year = clock.TodayIst().FiscalYear();
        if (stored is not null && await BranchRepository.HasNumbersInYearAsync(stored.Id, year, scope, ct))
            errors.Add(MessageCodes.InvoicePrefixLocked, "invoicePrefix", new { year = $"{year}-{(year + 1) % 100:D2}" });
    }

    /// <summary>Everything that would be stranded at an inactive branch, reported together.</summary>
    private static async Task CheckDeactivationAsync(Branch stored, ClientWriteScope scope, FieldErrors errors, CancellationToken ct)
    {
        if (stored.IsDefault) errors.Add(MessageCodes.BranchDefaultActive, "isActive");
        var inUse = await BranchRepository.InUseAsync(stored.Id, scope, ct);
        if (inUse.InStockTags > 0) errors.Add(MessageCodes.BranchHasStock, "isActive", new { count = inUse.InStockTags });
        if (inUse.Drafts > 0) errors.Add(MessageCodes.BranchHasDrafts, "isActive", new { count = inUse.Drafts });
        if (inUse.Users > 0)
            errors.Add(MessageCodes.BranchHasUsers, "isActive", new { count = inUse.Users, users = string.Join(", ", inUse.FirstUsers) });
    }

    private static Branch Normalize(BranchSaveItem i) => new()
    {
        Id = i.Id ?? 0,
        Code = FieldErrors.Clean(i.Code)?.ToUpperInvariant() ?? "",
        Name = FieldErrors.Clean(i.Name) ?? "",
        LegalName = FieldErrors.Clean(i.LegalName),
        Gstin = FieldErrors.Clean(i.Gstin)?.ToUpperInvariant(),
        BisLicenseNo = FieldErrors.Clean(i.BisLicenseNo),
        Phone = PhoneNumbers.Clean(i.Phone),
        Address = FieldErrors.Clean(i.Address),
        City = FieldErrors.Clean(i.City),
        Pincode = FieldErrors.Clean(i.Pincode),
        StateCode = FieldErrors.Clean(i.StateCode),
        InvoicePrefix = FieldErrors.Clean(i.InvoicePrefix)?.ToUpperInvariant(),
        RowVersion = i.RowVersion,
    };

    private static void Validate(Branch b, bool isAdd, FieldErrors errors)
    {
        if (isAdd)
        {
            MasterSave.Code(errors, "code", b.Code, 20);
            errors.Required("stateCode", b.StateCode);
            if (b.StateCode is not null && !StateCodes.IsValid(b.StateCode)) errors.Add(MessageCodes.StateCodeInvalid, "stateCode");
        }
        errors.Required("name", b.Name);
        errors.MaxLength("name", b.Name, 150);
        errors.MaxLength("legalName", b.LegalName, 200);
        errors.MaxLength("address", b.Address, 500);
        errors.MaxLength("city", b.City, 100);
        errors.MaxLength("bisLicenseNo", b.BisLicenseNo, 30);
        if (b.Phone is not null && !PhoneNumbers.IsValid(b.Phone)) errors.Add(MessageCodes.PhoneInvalid, "phone");
        if (b.Pincode is not null && !PincodePattern().IsMatch(b.Pincode)) errors.Add(MessageCodes.PincodeInvalid, "pincode");
        if (b.InvoicePrefix is not null && !PrefixPattern().IsMatch(b.InvoicePrefix)) errors.Add(MessageCodes.InvoicePrefixInvalid, "invoicePrefix");

        // The first two digits of a GSTIN are the state of the registration: one that contradicts the branch's state would
        // put another state's GSTIN on bills taxed for this one.
        if (b.Gstin is not null)
        {
            if (!Gstin.IsValid(b.Gstin)) errors.Add(MessageCodes.GstinInvalid, "gstin");
            else if (StateCodes.IsValid(b.StateCode) && Gstin.ContradictsState(b.Gstin, b.StateCode))
                errors.Add(MessageCodes.GstinStateMismatch, "gstin", new { state = Gstin.StateOf(b.Gstin) });
        }
    }

    private static BranchDto ToDto(Branch b) => new(
        b.Id, b.Code, b.Name, b.LegalName, b.Gstin, b.BisLicenseNo, b.Phone, b.Address, b.City, b.Pincode, b.StateCode,
        b.InvoicePrefix, b.IsDefault, b.IsActive, b.RowVersion ?? 1);

    [GeneratedRegex("^[1-9][0-9]{5}$")]
    private static partial Regex PincodePattern();

    /// <summary>The same rule as the column's check (migration 112).</summary>
    [GeneratedRegex("^[A-Z]{1,4}$")]
    private static partial Regex PrefixPattern();
}
