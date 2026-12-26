using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Purities;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Ledger;
using CaratFlow.Api.Sales.Billing;
using Npgsql;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// Prices a bill, and holds it as a DRAFT (D18). The client only says WHICH tags, discounts, old gold and payments;
/// every rate, weight, making charge and GST percentage is read by <see cref="InvoicePricer"/>. A draft takes no number
/// and claims no tag; <see cref="InvoicePostService"/> posts it. Everything is limited to the signed-in branch (D2).
/// </summary>
[Scoped]
public sealed class InvoiceService(
    InvoiceRepository invoices, InvoicePricer pricer, TagQueries tags, TransactionRunner transactions, IClientDb db, IClientContext context,
    TimeProvider clock)
{
    /// <summary>Far above any real bill; keeps one request's work (and the SMALLINT line numbers) bounded.</summary>
    private const int MaxRows = 500;

    public async Task<PricedInvoice> CalculateAsync(InvoiceRequest request, CancellationToken ct) =>
        ToResult((await PriceAsync(request, forSave: false, scope: null, ct)).Priced);

    /// <summary>
    /// Creates a draft, or replaces the draft <c>Id</c> names. Pricing runs BEFORE the transaction, so no lock is held
    /// meanwhile. A tag or rate that changes in between is harmless on a draft: the line keeps the scanned row_version,
    /// and posting claims the tag at that version and prices the bill again.
    /// </summary>
    /// <para>
    /// A NEW bill with a save key is safe to send again (D18 "No answer"). The key is looked up FIRST, before pricing:
    /// a repeat of a save that did arrive answers that bill as stored and writes nothing, so it can't fail with
    /// RATE_NOT_SET or TAG_NOT_AVAILABLE although the bill is held. Two equal saves at the same moment both miss the
    /// lookup; the unique index then stops the second, whose answer is the first one's bill.
    /// </para>
    public async Task<PricedInvoice> SaveAsync(InvoiceRequest request, CancellationToken ct)
    {
        if (request.Id is not null && request.RowVersion is null) AppErrors.Validation(MessageCodes.ValidationError, field: "rowVersion");
        // With an id the key is ignored: it was fixed when the bill was inserted.
        var saveKey = request.Id is null ? request.SaveKey : null;
        // All zeros is what a broken client sends; as a key it would make every such bill "the same bill".
        if (saveKey == Guid.Empty) AppErrors.Validation(MessageCodes.ValidationError, field: "saveKey");

        if (saveKey is { } key && await AlreadySavedAsync(key, ct) is { } stored) return stored;

        var (priced, _) = await PriceAsync(request, forSave: true, scope: null, ct);
        var header = priced.Header;
        header.Id = request.Id ?? 0;
        header.RowVersion = request.RowVersion;
        header.SaveKey = saveKey;

        long id;
        int version;
        long? estimateId;
        string? estimateNo;
        try
        {
            (id, version, estimateId, estimateNo) = await transactions.ExecuteAsync(async (scope, token) =>
            {
                var changes = new SaveObj<Invoice>();
                if (request.Id is null)
                {
                    changes.Add.Add(header);
                }
                else
                {
                    await RequireThisBranchAsync(header.Id, scope, token);
                    changes.Update.Add(header);
                }
                // The estimate it was made from (D19): fixed by the first save, and always this branch's.
                header.EstimateId = request.Id is null ? request.EstimateId : await InvoiceRepository.EstimateOfAsync(header.Id, scope, token);
                var fromEstimate = await RequireEstimateAsync(header.EstimateId, context.BranchId, scope, token);
                // Always writes the header, also when only a line changed: that moves row_version, so of two users saving
                // one draft the second gets CONCURRENCY_CONFLICT. A posted bill is refused here (DOCUMENT_POSTED).
                var saved = await invoices.SaveAsync(changes, scope, token);
                var invoiceId = request.Id ?? saved.InsertedKeys[0];
                await InvoiceRepository.ReplaceChildrenAsync(invoiceId, priced.Result, priced.Bill.Payments, scope, token);
                return (invoiceId, saved.RowVersions![invoiceId], header.EstimateId, fromEstimate);
            }, ct);
        }
        // The same save arrived twice at once, and the other one committed first. This transaction is aborted (and
        // rolled back by the runner), so the bill is read on a new connection. Any other unique violation stays an error.
        catch (PostgresException pg) when (saveKey is not null && pg.SqlState == PostgresErrorCodes.UniqueViolation
                                           && pg.ConstraintName == SaveKeyIndex)
        {
            return await AlreadySavedAsync(saveKey.Value, ct)
                   // Gone again in between (the other save's bill was deleted): the key is free, so the next save works.
                   ?? throw Conflict();
        }

        return ToResult(priced with
        {
            Bill = priced.Bill with { Id = id, RowVersion = version, EstimateId = estimateId, EstimateNo = estimateNo },
        });
    }

    /// <summary>
    /// The number of the estimate a bill names (D19), checked on every save and on post; null when it names none. The
    /// foreign key only proves that it exists: that it is THIS branch's is checked here (D2).
    /// </summary>
    public static async Task<string?> RequireEstimateAsync(long? estimateId, long branchId, ClientWriteScope scope, CancellationToken ct)
    {
        if (estimateId is not { } id) return null;
        var number = await InvoiceRepository.EstimateNoAsync(id, branchId, scope, ct);
        if (number is null) AppErrors.Validation(MessageCodes.EstimateNotFound, field: "estimateId");
        return number;
    }

    /// <summary>The unique index of migration 114.</summary>
    private const string SaveKeyIndex = "ux_invoice_save_key";

    /// <summary>
    /// The bill this key was saved with, as stored and with <c>AlreadySaved</c>; null when there is none. Another
    /// branch's bill is refused without a word about it (D2).
    /// </summary>
    private async Task<PricedInvoice?> AlreadySavedAsync(Guid key, CancellationToken ct)
    {
        var found = await invoices.FindBySaveKeyAsync(key, ct);
        if (found is null) return null;
        if (found.BranchId != context.BranchId) AppErrors.Conflict(MessageCodes.InvoiceSaveKeyOtherBranch);
        // Deleted between the two reads: not a 404 for a bill the counter never had, nor a 500. The counter keeps the
        // bill and its key on the screen, and the next save stores it.
        var bill = await invoices.GetStoredAsync(found.Id, context.BranchId, clock.TodayIst(), ct) ?? throw Conflict();
        return new PricedInvoice(bill, StateAssumed: false, Problems: [], AlreadySaved: true);
    }

    private static AppException Conflict() => new(MessageCodes.ConcurrencyConflict, StatusCodes.Status409Conflict);

    private static PricedInvoice ToResult(PricedBill priced) => new(priced.Bill, priced.StateAssumed, priced.Problems);

    public async Task<InvoiceDto> GetAsync(long id, CancellationToken ct)
    {
        var bill = await invoices.GetStoredAsync(id, context.BranchId, clock.TodayIst(), ct);
        if (bill is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return bill;
    }

    public async Task<BillOnAccount?> OnAccountAsync(long id, CancellationToken ct)
    {
        var bill = await GetAsync(id, ct); // this branch's (D2)
        await using var conn = await db.OpenAsync(ct);
        return await AccountService.OfBillAsync(bill, clock.TodayIst(), conn, null, ct);
    }

    public Task<PagedResult<DraftListItem>> ListDraftsAsync(GridQueryRequest query, CancellationToken ct) =>
        invoices.ListDraftsAsync(query, context.BranchId, ct);

    /// <summary>Lines, old gold and payments go with the header (ON DELETE CASCADE); the change history keeps all of it (D15).</summary>
    public async Task DeleteDraftAsync(long id, int? rowVersion, CancellationToken ct)
    {
        if (rowVersion is null) AppErrors.Validation(MessageCodes.ValidationError, field: "rowVersion");

        await transactions.ExecuteAsync(async (scope, token) =>
        {
            await RequireThisBranchAsync(id, scope, token);
            var changes = new SaveObj<Invoice>();
            changes.Delete.Add(new Invoice { Id = id, RowVersion = rowVersion });
            await invoices.SaveAsync(changes, scope, token); // refuses a posted bill and a stale version
        }, ct);
    }

    private async Task RequireThisBranchAsync(long id, ClientWriteScope scope, CancellationToken ct)
    {
        if (!await InvoiceRepository.ExistsAsync(id, context.BranchId, scope, ct)) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
    }

    // ---- pricing ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Checks and prices what the counter sent. Also how an ESTIMATE is priced (EstimateService, D19): one path, so an
    /// estimate and a bill of the same pieces can't differ. With a scope every read runs in that transaction, and the
    /// branch row returned stays locked FOR SHARE until it ends.
    /// </summary>
    public async Task<(PricedBill Priced, BillingBranch Branch)> PriceAsync(
        InvoiceRequest request, bool forSave, ClientWriteScope? scope, CancellationToken ct)
    {
        var input = Validate(request, forSave);
        var branch = await pricer.BranchAsync(scope, ct);
        var now = clock.GetUtcNow(); // after the wait for the branch lock: the date and the rates are those of the save
        var customer = request.PartyId is { } partyId
            ? await pricer.PartyAsync(partyId, scope, ct)
            : InvoicePricer.WalkIn(request.CustName, request.CustPhone, request.CustAddress, request.CustStateCode);
        var scanned = await TagsAsync(input.Lines, scope, ct);
        // earlierCashToday is 0 here: cash on the person's other bills today is added up when the bill is POSTED.
        return (await pricer.PriceAsync(input, customer, branch, scanned, now, earlierCashToday: 0m, scope, ct), branch);
    }

    /// <summary>
    /// The scanned tags, in scan order. Reports every bad line at once (409), with the codes of
    /// <see cref="TagStockService.ClaimAsync"/>. Another branch's tag is named by its id: its number never leaks.
    /// </summary>
    private async Task<IReadOnlyList<BillableTag>> TagsAsync(IReadOnlyList<ScannedLine> lines, ClientWriteScope? scope, CancellationToken ct)
    {
        var found = await tags.ForBillingAsync(lines.Select(l => l.TagId).ToArray(), context.BranchId, scope, ct);
        var problems = new List<AppErrorDetail>();
        var result = new List<BillableTag>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var tag = found.GetValueOrDefault(lines[i].TagId);
            if (tag is not { Status: TagStatus.InStock })
                problems.Add(AppErrors.Detail(MessageCodes.TagNotAvailable, $"lines[{i}].tagId", new { tagNo = tag?.TagNo ?? lines[i].TagId.ToString() }));
            else if (tag.RowVersion != lines[i].RowVersion)
                problems.Add(AppErrors.Detail(MessageCodes.TagChangedSinceScan, $"lines[{i}].tagId", new { tagNo = tag.TagNo }));
            else
                result.Add(tag);
        }
        if (problems.Count > 0) throw new AppException(problems, StatusCodes.Status409Conflict);
        return result;
    }

    // ---- request checks that need no database ----------------------------------------------------------------

    /// <summary>
    /// Reports every error at once. <paramref name="forSave"/> adds the checks only a stored bill needs, so the
    /// preview keeps working while the cashier is still typing a phone number or a UPI reference. Number ranges and
    /// decimals are BillCalculator's.
    /// </summary>
    private static PricingInput Validate(InvoiceRequest request, bool forSave)
    {
        var errors = new FieldErrors();
        var lines = Rows(errors, "lines", request.Lines);
        var oldGold = Rows(errors, "oldGold", request.OldGold);
        var payments = Rows(errors, "payments", request.Payments);
        errors.ThrowIfAny();

        if (forSave && lines.Count == 0 && oldGold.Count == 0) errors.Add(MessageCodes.FieldRequired, "lines");

        var seen = new HashSet<long>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].TagId is not { } tagId) errors.Add(MessageCodes.FieldRequired, $"lines[{i}].tagId");
            else if (!seen.Add(tagId)) errors.Add(MessageCodes.ValidationError, $"lines[{i}].tagId"); // one line per tag
            if (lines[i].TagRowVersion is null) errors.Add(MessageCodes.FieldRequired, $"lines[{i}].tagRowVersion");
        }

        var metals = new List<OldMetal>();
        for (var i = 0; i < oldGold.Count; i++)
        {
            var (o, path) = (oldGold[i], $"oldGold[{i}]");
            var description = FieldErrors.Clean(o.Description);
            var metal = FieldErrors.Clean(o.MetalType)?.ToUpperInvariant();
            if (metal is null) errors.Add(MessageCodes.FieldRequired, $"{path}.metalType");
            else if (metal is not (MetalTypes.Gold or MetalTypes.Silver)) errors.Add(MessageCodes.OldMetalNotAccepted, $"{path}.metalType", new { metal });
            if (o.GrossWt is null) errors.Add(MessageCodes.FieldRequired, $"{path}.grossWt");
            if (o.TouchPercent is null) errors.Add(MessageCodes.FieldRequired, $"{path}.touchPercent");
            if (forSave)
            {
                errors.Required($"{path}.description", description);
                errors.MaxLength($"{path}.description", description, 200);
            }
            metals.Add(new OldMetal(description ?? "", metal ?? "", o.GrossWt ?? 0, o.LessWt ?? 0, o.TouchPercent ?? 0));
        }

        var paid = new List<BillPayment>();
        for (var i = 0; i < payments.Count; i++)
        {
            var (p, path) = (payments[i], $"payments[{i}]");
            var mode = FieldErrors.Clean(p.Mode)?.ToUpperInvariant() ?? "";
            var reference = FieldErrors.Clean(p.Reference);
            if (mode.Length == 0) errors.Add(MessageCodes.FieldRequired, $"{path}.mode");
            else if (!PaymentModes.All.Contains(mode)) errors.Add(MessageCodes.ValidationError, $"{path}.mode");
            if (p.Amount is null) errors.Add(MessageCodes.FieldRequired, $"{path}.amount");
            if (forSave)
            {
                if (PaymentModes.NeedsReference(mode)) errors.Required($"{path}.reference", reference);
                errors.MaxLength($"{path}.reference", reference, 60);
            }
            paid.Add(new BillPayment(mode, p.Amount ?? 0, reference));
        }

        if (request.PartyId is null)
        {
            // The state decides the tax type, so it is checked for the preview too.
            if (FieldErrors.Clean(request.CustStateCode) is { } state && !StateCodes.IsValid(state))
                errors.Add(MessageCodes.StateCodeInvalid, "custStateCode");
            if (forSave)
            {
                errors.MaxLength("custName", FieldErrors.Clean(request.CustName), 200);
                errors.MaxLength("custAddress", FieldErrors.Clean(request.CustAddress), 500);
                if (PhoneNumbers.Clean(request.CustPhone) is { } phone && !PhoneNumbers.IsValid(phone)) errors.Add(MessageCodes.PhoneInvalid, "custPhone");
            }
        }
        errors.ThrowIfAny();

        return new PricingInput(
            lines.Select(l => new ScannedLine(l.TagId!.Value, l.TagRowVersion!.Value, l.DiscountAmount ?? 0)).ToList(), metals, paid,
            request.RestOnUdhaar);
    }

    /// <summary>A missing list is empty; JSON <c>[null]</c> and an absurd number of rows are refused.</summary>
    private static IReadOnlyList<T> Rows<T>(FieldErrors errors, string field, IReadOnlyList<T?>? rows) where T : class
    {
        if (rows is null) return [];
        var present = rows.OfType<T>().ToList();
        if (present.Count != rows.Count || rows.Count > MaxRows) errors.Add(MessageCodes.ValidationError, field);
        return present;
    }
}
