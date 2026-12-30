using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Parties;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Npgsql;

namespace CaratFlow.Api.Sales.Estimates;

/// <summary>
/// Estimates (D19): saves one, reads one, and says what a bill made from one starts with. The price comes from
/// <see cref="InvoiceService.PriceAsync"/>, the bill's own path: there is no second copy of the maths. An estimate claims
/// no tag, takes no money and is never changed.
/// </summary>
[Scoped]
public sealed class EstimateService(
    EstimateRepository estimates, InvoiceService invoices, PartyRepository parties, TransactionRunner transactions,
    IClientContext context, TimeProvider clock, BillingSettings settings)
{
    /// <summary>The unique index of migration 118.</summary>
    private const string SaveKeyIndex = "ux_estimate_save_key";

    /// <summary>
    /// Safe to repeat: the key is looked up FIRST, so a save whose answer was lost answers the estimate it made, also when
    /// a piece was sold or the rate changed since. Two at the same moment: the unique index stops the second.
    /// </summary>
    public async Task<EstimateSaveResponse> SaveAsync(EstimateRequest request, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (request.SaveKey is null || request.SaveKey == Guid.Empty) errors.Add(MessageCodes.ValidationError, "saveKey");
        if (request.Shown is null) errors.Add(MessageCodes.FieldRequired, "shown");
        if (request.Lines is null or { Count: 0 }) errors.Add(MessageCodes.FieldRequired, "lines"); // old gold alone is no offer
        errors.ThrowIfAny();
        var key = request.SaveKey!.Value;

        if (await AlreadySavedAsync(key, ct) is { } stored) return stored;

        long id;
        try
        {
            id = await transactions.ExecuteAsync((scope, token) => InsertAsync(request, key, scope, token), ct);
        }
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName == SaveKeyIndex)
        {
            // The other save of the same key committed first; an estimate is never deleted, so it is there.
            return (await AlreadySavedAsync(key, ct))!;
        }
        return new EstimateSaveResponse(await GetAsync(id, ct), AlreadySaved: false);
    }

    private async Task<long> InsertAsync(EstimateRequest request, Guid key, ClientWriteScope scope, CancellationToken ct)
    {
        // Priced INSIDE the transaction, which holds the branch row FOR SHARE (as posting does): the prefix and the shop
        // details can't change between the price and the number. The customer's and tags' rows are only read.
        var bill = new InvoiceRequest(Id: null, RowVersion: null, request.PartyId, request.CustName, request.CustPhone,
            request.CustAddress, request.CustStateCode, request.Lines, request.OldGold, Payments: null);
        var (priced, branch) = await invoices.PriceAsync(bill, forSave: true, scope, ct);

        // PricedBill.Problems (PAN, cash, buyer details, GSTIN) are about a BILL: they never refuse an estimate.
        RefuseMissingShopDetails(branch);
        var now = EstimateTotals.Of(priced.Bill.Totals);
        if (now != request.Shown)
            AppErrors.Conflict(MessageCodes.EstimatePriceChanged, new { oldNet = request.Shown!.NetPayable, newNet = now.NetPayable });
        if (now.NetPayable < 0)
            AppErrors.Validation(MessageCodes.OldGoldExceedsBill, "oldGold", new { excess = -now.NetPayable });

        var date = priced.Header.InvoiceDate;
        var validUntil = date.AddDays(EstimateSettings.ValidDays(await EstimateRepository.ValidDaysAsync(scope, ct)));

        // The number comes last, so the series row is locked only for the inserts. A rollback gives it back.
        var year = date.FiscalYear();
        var number = await EstimateRepository.NextNumberAsync(context.BranchId, year, scope, ct);
        if (number is null) AppErrors.BusinessRule(MessageCodes.EstimateSeriesFull, new { branch = branch.Name });
        var estimateNo = $"{branch.InvoicePrefix}/E{year % 100:D2}{(year + 1) % 100:D2}/{number:D6}";
        return await EstimateRepository.InsertAsync(priced, branch, estimateNo, validUntil, request.SourceInvoiceId, key, scope, ct);
    }

    /// <summary>Only what an estimate itself needs: a number, and who offers it. A shop still waiting for its GSTIN may estimate.</summary>
    private static void RefuseMissingShopDetails(BillingBranch branch)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(branch.LegalName) && string.IsNullOrWhiteSpace(branch.Name)) missing.Add("BRANCH_LEGAL_NAME");
        if (string.IsNullOrWhiteSpace(branch.Address)) missing.Add("BRANCH_ADDRESS");
        if (branch.InvoicePrefix is null) missing.Add("BRANCH_INVOICE_PREFIX");
        if (missing.Count > 0)
            AppErrors.BusinessRule(MessageCodes.EstimateShopDetailsMissing, new { branch = branch.Name, missing = new MessageKeys(missing) });
    }

    private async Task<EstimateSaveResponse?> AlreadySavedAsync(Guid key, CancellationToken ct)
    {
        if (await estimates.FindBySaveKeyAsync(key, ct) is not { } found) return null;
        if (found.BranchId != context.BranchId) AppErrors.Conflict(MessageCodes.EstimateSaveKeyOtherBranch);
        return new EstimateSaveResponse(await GetAsync(found.Id, ct), AlreadySaved: true);
    }

    public async Task<EstimateDto> GetAsync(long id, CancellationToken ct) => ToDto(await StoredAsync(id, ct));

    public async Task<EstimatePrintResponse> PrintAsync(long id, CancellationToken ct)
    {
        var estimate = await GetAsync(id, ct);
        return new EstimatePrintResponse(estimate, InvoicePrintService.TaxSummary(estimate.Lines), InvoicePrintService.Sums(estimate.Lines));
    }

    private async Task<StoredEstimate> StoredAsync(long id, CancellationToken ct)
    {
        var stored = await estimates.GetAsync(id, context.BranchId, clock.TodayIst(), ct);
        if (stored is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id }); // another branch's reads as missing (D2)
        return stored;
    }

    private EstimateDto ToDto(StoredEstimate s)
    {
        var h = s.Header;
        var totals = new BillTotals(h.IsInterState, h.TaxRuleVersion, h.TaxableTotal, h.CgstTotal, h.SgstTotal, h.IgstTotal,
            h.InvoiceTotal, h.OldGoldTotal, h.RoundOff, h.NetPayable, PaidTotal: 0m);
        // The bill's own legal check decides whether the bill for this would need a PAN.
        var buyer = new BillBuyer(h.CustName, h.CustAddress, h.CustStateCode, Gstin: null, h.HasPan, HasPartyOrPhone: true);
        var pan = BillComplianceChecker.Check(totals, [], buyer, earlierCashToday: 0m, settings.Compliance)
            .Any(p => p.MessageCode == MessageCodes.PanRequired);
        return new EstimateDto(h.Id, h.EstimateNo, h.EstimateDate, h.ValidUntil, h.Status, h.Pieces, h.PiecesSold,
            new EstimateSeller(h.SellerName, h.SellerLegalName, h.SellerAddress, h.SellerPhone),
            h.PartyId, h.CustName, h.CustPhone, h.CustAddress, h.CustStateCode, EstimateTotals.Of(totals), s.Lines, s.OldGold,
            h.CreatedAt, h.CreatedBy, pan ? settings.Compliance.PanAbove : null, s.Bills);
    }

    /// <summary>
    /// What a new bill made from this estimate starts with. Reads only. The pieces come with their CURRENT versions: the
    /// customer pays today's price for the piece as it is today, and the counter shows both totals.
    /// </summary>
    public async Task<EstimateForBill> ForBillAsync(long id, CancellationToken ct)
    {
        var s = await StoredAsync(id, ct);
        var h = s.Header;

        var lines = new List<EstimateBillLine>();
        var leftOut = new List<LeftOutPiece>();
        var changed = new List<ChangedPiece>();
        foreach (var line in s.Lines)
        {
            var now = s.Pieces[line.TagId]; // a tag is never deleted (110)
            if (now.BranchId != context.BranchId) { leftOut.Add(new(line.TagNo, LeftOutReasons.OtherBranch, null)); continue; }
            if (now.Status == TagStatus.Sold) { leftOut.Add(new(line.TagNo, LeftOutReasons.Sold, now.SoldOn)); continue; }
            if (now.Status == TagStatus.SentBack) { leftOut.Add(new(line.TagNo, LeftOutReasons.SentBack, null)); continue; }
            if (now.Status != TagStatus.InStock) { leftOut.Add(new(line.TagNo, LeftOutReasons.Removed, null)); continue; }
            lines.Add(new EstimateBillLine(line.TagId, line.TagNo, now.RowVersion, line.DiscountAmount));
            if (Changes(line, now) is { Count: > 0 } changes) changed.Add(new ChangedPiece(line.TagNo, changes));
        }

        // The customer as they are now (a corrected address, a new GSTIN), or as on the estimate when there is no account
        // to bill any more.
        var party = h.PartyId is { } partyId ? await parties.GetVisibleAsync(partyId, context.BranchId, scope: null, ct) : null;
        if (party is not { IsActive: true, IsCustomer: true }) party = null;

        var goldTakenOn = s.Bills.FirstOrDefault(b => b is { Status: DocumentStatus.Posted, OldGoldTotal: > 0 })?.InvoiceNo;
        var gold = goldTakenOn is null ? s.OldGold : [];

        return new EstimateForBill(h.Id, h.EstimateNo, h.EstimateDate, h.ValidUntil, Expired: h.ValidUntil < clock.TodayIst(), h.NetPayable,
            party?.Id, PartyInactive: h.PartyId is not null && party is null,
            party?.Name ?? h.CustName, party is null ? h.CustPhone : party.Phone, party is null ? h.CustAddress : party.Address,
            party is null ? h.CustStateCode : party.StateCode, party?.Gstin,
            lines, leftOut, changed, gold, s.OldGold.Count > 0 ? goldTakenOn : null, s.Bills);
    }

    /// <summary>Only what changes the price. A new HUID or remark is no reason to stop a customer.</summary>
    private static List<string> Changes(InvoiceLineDto then, PieceNow now)
    {
        var changes = new List<string>();
        if (then.GrossWt != now.GrossWt || then.StoneWt != now.StoneWt || then.NetWt != now.NetWt) changes.Add(PieceChanges.Weight);
        if (then.PurityId != now.PurityId || then.TouchPercent != now.TouchPercent) changes.Add(PieceChanges.Purity);
        if (then.MakingType != now.MakingType || then.MakingValue != now.MakingValue) changes.Add(PieceChanges.Making);
        if (then.StoneAmount != now.StoneAmount) changes.Add(PieceChanges.Stones);
        return changes;
    }
}
