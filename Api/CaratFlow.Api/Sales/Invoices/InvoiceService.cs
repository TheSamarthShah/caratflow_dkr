using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Parties;
using CaratFlow.Api.Core.Purities;
using CaratFlow.Api.Core.Rates;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// Prices a bill, and holds it as a DRAFT (D18). The client only says WHICH tags, discounts, old gold and payments;
/// every rate, weight, making charge and GST percentage is read here. A draft takes no number and claims no tag.
/// Everything is limited to the signed-in branch (D2).
/// </summary>
[Scoped]
public sealed class InvoiceService(
    InvoiceRepository invoices,
    TagQueries tags,
    RateRepository rates,
    PartyRepository parties,
    TransactionRunner transactions,
    IClientContext context,
    BillingSettings settings,
    TimeProvider clock)
{
    /// <summary>Far above any real bill; keeps one request's work (and the SMALLINT line numbers) bounded.</summary>
    private const int MaxRows = 500;

    public async Task<PricedInvoice> CalculateAsync(InvoiceRequest request, CancellationToken ct) =>
        (await PriceAsync(request, forSave: false, ct)).Result;

    /// <summary>
    /// Creates a draft, or replaces the draft <c>Id</c> names. Pricing runs BEFORE the transaction, so no lock is held
    /// meanwhile. A tag or rate that changes in between is harmless on a draft: the line keeps the scanned row_version,
    /// and posting claims the tag at that version and prices the bill again.
    /// </summary>
    public async Task<PricedInvoice> SaveAsync(InvoiceRequest request, CancellationToken ct)
    {
        if (request.Id is not null && request.RowVersion is null) AppErrors.Validation(MessageCodes.ValidationError, field: "rowVersion");

        var (result, bill, header) = await PriceAsync(request, forSave: true, ct);
        header.Id = request.Id ?? 0;
        header.RowVersion = request.RowVersion;

        var (id, version) = await transactions.ExecuteAsync(async (scope, token) =>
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
            // Always writes the header, also when only a line changed: that moves row_version, so of two users saving
            // one draft the second gets CONCURRENCY_CONFLICT. A posted bill is refused here (DOCUMENT_POSTED).
            var saved = await invoices.SaveAsync(changes, scope, token);
            var invoiceId = request.Id ?? saved.InsertedKeys[0];
            await InvoiceRepository.ReplaceChildrenAsync(invoiceId, bill, result.Bill.Payments, scope, token);
            return (invoiceId, saved.RowVersions![invoiceId]);
        }, ct);

        return result with { Bill = result.Bill with { Id = id, RowVersion = version } };
    }

    public async Task<InvoiceDto> GetAsync(long id, CancellationToken ct)
    {
        var bill = await invoices.GetStoredAsync(id, context.BranchId, clock.TodayIst(), ct);
        if (bill is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        return bill;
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

    private async Task<(PricedInvoice Result, BillResult Bill, Invoice Header)> PriceAsync(InvoiceRequest request, bool forSave, CancellationToken ct)
    {
        // One instant for the whole bill: every rate and the bill date agree, also around midnight IST.
        var now = clock.GetUtcNow();
        var today = now.ToIstDate();
        var input = Validate(request, forSave);

        var branch = await invoices.BranchStateAsync(context.BranchId, ct);
        if (!PlaceOfSupply.IsStateCode(branch.StateCode)) AppErrors.BusinessRule(MessageCodes.BranchStateInvalid, new { branch = branch.Name });
        var customer = await CustomerAsync(request, ct);
        var supply = PlaceOfSupply.Decide(customer.StateCode, branch.StateCode!);

        var taxRule = await invoices.TaxRuleAsync(settings.TaxRuleCode, ct);
        // The line stores the HSN as 4 to 8 digits (migration 112); a typo there would otherwise only fail when saving.
        if (taxRule is null || taxRule.HsnCode.Length is < 4 or > 8 || !taxRule.HsnCode.All(char.IsAsciiDigit))
        {
            AppErrors.BusinessRule(MessageCodes.TaxRuleNotAvailable, new { code = settings.TaxRuleCode });
        }

        var scanned = await TagsAsync(input.Lines, ct);
        var fine = await FinePuritiesAsync(input.OldGold, ct);
        var current = await RatesAsync(scanned, input.OldGold, fine, now, ct);

        var bill = BillCalculator.Calculate(new BillInput(
            supply.IsInterState,
            scanned.Select((tag, i) => new BillLineInput(tag.ToClaimed(), tag.RowVersion, current[tag.PurityId].Id,
                current[tag.PurityId].SellRatePerGram, tag.StoneAmount, input.Lines[i].Discount, taxRule)).ToList(),
            input.OldGold.Select(o => new OldGoldInput(o.Description, o.MetalType, o.GrossWt, o.LessWt, o.TouchPercent,
                current[fine[o.MetalType].Id].Id, current[fine[o.MetalType].Id].BuyRatePerGram)).ToList(),
            input.Payments), BillRules.V1Assumed);

        bool NotToday(long purityId) => current[purityId].EffectiveFrom.ToIstDate() != today;
        var lines = bill.Lines.Select((line, i) => new InvoiceLineDto(line)
        {
            TagNo = scanned[i].TagNo, PurityCode = scanned[i].PurityCode, RateNotToday = NotToday(line.PurityId),
        }).ToList();
        var oldGold = bill.OldGold.Select(o => new InvoiceOldGoldDto(o) { RateNotToday = NotToday(fine[o.MetalType].Id) }).ToList();

        // A party's missing state is reported from the rule 46 limit on: the shop can complete the record. A walk-in
        // counts as buying in the branch's state, so for them only StateAssumed tells the counter.
        var buyer = new BillBuyer(customer.Name, customer.Address,
            request.PartyId is null ? supply.StateCode : customer.StateCode, customer.Gstin, customer.HasPan);
        // earlierCashToday is 0 for now: cash on the person's other bills today is added up when a bill is POSTED.
        var problems = BillComplianceChecker.Check(bill.Totals, input.Payments, buyer, earlierCashToday: 0m, settings.Compliance);

        var t = bill.Totals;
        var header = new Invoice
        {
            BranchId = context.BranchId, InvoiceDate = today, PartyId = request.PartyId,
            CustName = customer.Name, CustPhone = customer.Phone, CustAddress = customer.Address,
            CustStateCode = supply.StateCode, CustGstin = customer.Gstin,
            IsInterState = t.IsInterState, TaxRuleVersion = t.TaxRuleVersion,
            TaxableTotal = t.TaxableTotal, CgstTotal = t.CgstTotal, SgstTotal = t.SgstTotal, IgstTotal = t.IgstTotal,
            InvoiceTotal = t.InvoiceTotal, OldGoldTotal = t.OldGoldTotal, RoundOff = t.RoundOff,
            NetPayable = t.NetPayable, PaidTotal = t.PaidTotal,
        };
        var dto = new InvoiceDto(null, null, DocumentStatus.Draft, null, today, request.PartyId, customer.Name, customer.Phone,
            customer.Address, supply.StateCode, customer.Gstin, t, lines, oldGold, input.Payments,
            RateNotToday: lines.Any(l => l.RateNotToday) || oldGold.Any(o => o.RateNotToday));
        return (new PricedInvoice(dto, supply.StateAssumed, problems), bill, header);
    }

    /// <param name="StateCode">The customer's real state, null when unknown: the branch's is NOT filled in here.</param>
    private sealed record Customer(string? Name, string? Phone, string? Address, string? StateCode, string? Gstin, bool HasPan);

    /// <summary>A party's details come from the database, whatever the request says. A walk-in's come from the request.</summary>
    private async Task<Customer> CustomerAsync(InvoiceRequest request, CancellationToken ct)
    {
        if (request.PartyId is not { } partyId)
        {
            return new Customer(FieldErrors.Clean(request.CustName), PhoneNumbers.Clean(request.CustPhone),
                FieldErrors.Clean(request.CustAddress), FieldErrors.Clean(request.CustStateCode), Gstin: null, HasPan: false);
        }

        var party = await parties.GetVisibleAsync(partyId, context.BranchId, ct);
        // The same parties the counter's lookup offers (party.customer): active customers, shared or of this branch.
        if (party is not { IsActive: true, IsCustomer: true }) AppErrors.Validation(MessageCodes.PartyNotFound, field: "partyId");
        var state = FieldErrors.Clean(party.StateCode);
        if (state is not null && !PlaceOfSupply.IsStateCode(state)) AppErrors.Validation(MessageCodes.StateCodeInvalid, field: "partyId");
        return new Customer(party.Name, FieldErrors.Clean(party.Phone), FieldErrors.Clean(party.Address), state,
            FieldErrors.Clean(party.Gstin), HasPan: party.PanHmac is not null);
    }

    /// <summary>
    /// The scanned tags, in scan order. Reports every bad line at once (409), with the codes of
    /// <see cref="TagStockService.ClaimAsync"/>. Another branch's tag is named by its id: its number never leaks.
    /// </summary>
    private async Task<IReadOnlyList<BillableTag>> TagsAsync(IReadOnlyList<ScannedLine> lines, CancellationToken ct)
    {
        var found = await tags.ForBillingAsync(lines.Select(l => l.TagId).ToArray(), context.BranchId, ct);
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

    /// <summary>Metal → the purity whose buy rate values old gold. None or several: refused, never guessed.</summary>
    private async Task<IReadOnlyDictionary<string, FinePurity>> FinePuritiesAsync(IReadOnlyList<OldMetal> oldGold, CancellationToken ct)
    {
        var metals = oldGold.Select(o => o.MetalType).Distinct().ToArray();
        var byMetal = (await invoices.FinePuritiesAsync(metals, ct)).ToLookup(p => p.MetalType);
        foreach (var metal in metals)
        {
            if (byMetal[metal].Count() != 1) AppErrors.BusinessRule(MessageCodes.FinePurityNotSet, new { metal });
        }
        return metals.ToDictionary(m => m, m => byMetal[m].Single());
    }

    /// <summary>The rate in force for every purity on the bill. Names each purity without one.</summary>
    private async Task<IReadOnlyDictionary<long, CurrentRate>> RatesAsync(
        IReadOnlyList<BillableTag> scanned, IReadOnlyList<OldMetal> oldGold, IReadOnlyDictionary<string, FinePurity> fine,
        DateTimeOffset now, CancellationToken ct)
    {
        var needed = scanned.Select((t, i) => (Id: t.PurityId, Code: t.PurityCode, Field: $"lines[{i}].tagId"))
            .Concat(oldGold.Select((o, i) => (Id: fine[o.MetalType].Id, Code: fine[o.MetalType].Code, Field: $"oldGold[{i}].metalType")))
            .DistinctBy(p => p.Id).ToList();
        var current = await rates.CurrentAsync(needed.Select(p => p.Id).ToArray(), context.BranchId, now, ct);

        var errors = new FieldErrors();
        foreach (var p in needed.Where(p => !current.ContainsKey(p.Id))) errors.Add(MessageCodes.RateNotSet, p.Field, new { purity = p.Code });
        errors.ThrowIfAny();
        return current;
    }

    // ---- request checks that need no database ----------------------------------------------------------------

    private sealed record ScannedLine(long TagId, int RowVersion, decimal Discount);
    private sealed record OldMetal(string Description, string MetalType, decimal GrossWt, decimal LessWt, decimal TouchPercent);
    private sealed record CheckedInput(IReadOnlyList<ScannedLine> Lines, IReadOnlyList<OldMetal> OldGold, IReadOnlyList<BillPayment> Payments);

    /// <summary>
    /// Reports every error at once. <paramref name="forSave"/> adds the checks only a stored bill needs, so the
    /// preview keeps working while the cashier is still typing a phone number or a UPI reference. Number ranges and
    /// decimals are BillCalculator's.
    /// </summary>
    private static CheckedInput Validate(InvoiceRequest request, bool forSave)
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
            if (FieldErrors.Clean(request.CustStateCode) is { } state && !PlaceOfSupply.IsStateCode(state))
                errors.Add(MessageCodes.StateCodeInvalid, "custStateCode");
            if (forSave)
            {
                errors.MaxLength("custName", FieldErrors.Clean(request.CustName), 200);
                errors.MaxLength("custAddress", FieldErrors.Clean(request.CustAddress), 500);
                if (PhoneNumbers.Clean(request.CustPhone) is { } phone && !PhoneNumbers.IsValid(phone)) errors.Add(MessageCodes.PhoneInvalid, "custPhone");
            }
        }
        errors.ThrowIfAny();

        return new CheckedInput(
            lines.Select(l => new ScannedLine(l.TagId!.Value, l.TagRowVersion!.Value, l.DiscountAmount ?? 0)).ToList(), metals, paid);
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
