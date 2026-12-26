using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Parties;
using CaratFlow.Api.Core.Rates;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Sales.Invoices;

// ---- What a bill is priced from: ids and typed values only, never a price ----------------------------------------

/// <param name="RowVersion">The tag's row_version as SCANNED.</param>
public sealed record ScannedLine(long TagId, int RowVersion, decimal Discount);
public sealed record OldMetal(string Description, string MetalType, decimal GrossWt, decimal LessWt, decimal TouchPercent);
/// <param name="RestOnUdhaar">What is not paid now goes on the customer's account (D24).</param>
public sealed record PricingInput(
    IReadOnlyList<ScannedLine> Lines, IReadOnlyList<OldMetal> OldGold, IReadOnlyList<BillPayment> Payments, bool RestOnUdhaar = false);

/// <param name="StateCode">The customer's real state, null when unknown: the branch's is NOT filled in here.</param>
public sealed record BillCustomer(
    long? PartyId, string? Name, string? Phone, string? Address, string? StateCode, string? Gstin, bool HasPan);

/// <param name="Bill">For the screen, without id and row version.</param>
/// <param name="Problems">Legal problems: warnings on a draft, a refusal when posting.</param>
/// <param name="Result">For the line tables.</param>
/// <param name="Header">For <c>sales.invoice</c>.</param>
public sealed record PricedBill(
    InvoiceDto Bill, bool StateAssumed, IReadOnlyList<AppErrorDetail> Problems, BillResult Result, Invoice Header);

/// <summary>
/// Prices a bill from the database's rates, tags and tax rule (D18). Shared by drafts and posting, so a bill is posted by
/// exactly the maths that showed it. Every read takes the caller's transaction: posting passes its scope (it holds locks),
/// a preview or draft passes null.
/// </summary>
[Scoped]
public sealed class InvoicePricer(
    InvoiceRepository invoices, RateRepository rates, PartyRepository parties, IClientContext context, BillingSettings settings)
{
    /// <summary>The signed-in branch, with a usable state. With a scope its row stays locked until the post commits.</summary>
    public async Task<BillingBranch> BranchAsync(ClientWriteScope? scope, CancellationToken ct)
    {
        var branch = await invoices.BillingBranchAsync(context.BranchId, scope, ct);
        // Deactivated after this session signed in: the refresh ends the session, but its access token still works for
        // up to 30 minutes. Refused here, so neither a price nor a post comes from a closed branch.
        if (!branch.IsActive) AppErrors.BusinessRule(MessageCodes.BranchInactive, new { branch = branch.Name });
        if (!StateCodes.IsValid(branch.StateCode)) AppErrors.BusinessRule(MessageCodes.BranchStateInvalid, new { branch = branch.Name });
        return branch;
    }

    /// <summary>A party's details as they are now in the database, whatever the request or draft says.</summary>
    public async Task<BillCustomer> PartyAsync(long partyId, ClientWriteScope? scope, CancellationToken ct)
    {
        var party = await parties.GetVisibleAsync(partyId, context.BranchId, scope, ct);
        // The same parties the counter's lookup offers (party.customer): active customers, shared or of this branch.
        if (party is not { IsActive: true, IsCustomer: true }) AppErrors.Validation(MessageCodes.PartyNotFound, field: "partyId");
        var state = FieldErrors.Clean(party.StateCode);
        if (state is not null && !StateCodes.IsValid(state)) AppErrors.Validation(MessageCodes.StateCodeInvalid, field: "partyId");
        return new BillCustomer(partyId, party.Name, FieldErrors.Clean(party.Phone), FieldErrors.Clean(party.Address), state,
            FieldErrors.Clean(party.Gstin), HasPan: party.PanHmac is not null);
    }

    /// <summary>A walk-in has no GSTIN and no stored PAN: a buyer who needs either is picked as a party.</summary>
    public static BillCustomer WalkIn(string? name, string? phone, string? address, string? stateCode) =>
        new(null, FieldErrors.Clean(name), PhoneNumbers.Clean(phone), FieldErrors.Clean(address), FieldErrors.Clean(stateCode),
            Gstin: null, HasPan: false);

    /// <param name="scanned">The tags of <paramref name="input"/>'s lines, in the same order.</param>
    /// <param name="now">One instant for the whole bill: every rate and the bill date agree, also around midnight IST.</param>
    /// <param name="earlierCashToday">Cash taken from this person today on other bills; 0 when that is not known yet.</param>
    public async Task<PricedBill> PriceAsync(
        PricingInput input, BillCustomer customer, BillingBranch branch, IReadOnlyList<BillableTag> scanned, DateTimeOffset now,
        decimal earlierCashToday, ClientWriteScope? scope, CancellationToken ct)
    {
        var today = now.ToIstDate();
        var supply = PlaceOfSupply.Decide(customer.StateCode, branch.StateCode!);

        var taxRule = await invoices.TaxRuleAsync(settings.TaxRuleCode, scope, ct);
        // The line stores the HSN as 4 to 8 digits (migration 112); a typo there would otherwise only fail when saving.
        if (taxRule is null || taxRule.HsnCode.Length is < 4 or > 8 || !taxRule.HsnCode.All(char.IsAsciiDigit))
        {
            AppErrors.BusinessRule(MessageCodes.TaxRuleNotAvailable, new { code = settings.TaxRuleCode });
        }

        var fine = await FinePuritiesAsync(input.OldGold, scope, ct);
        var current = await RatesAsync(scanned, input.OldGold, fine, now, scope, ct);

        var bill = BillCalculator.Calculate(new BillInput(
            supply.IsInterState,
            // The SCANNED version, not the tag's own: a claim has already moved that one.
            scanned.Select((tag, i) => new BillLineInput(tag.ToClaimed(), input.Lines[i].RowVersion, current[tag.PurityId].Id,
                current[tag.PurityId].SellRatePerGram, tag.StoneAmount, input.Lines[i].Discount, taxRule)).ToList(),
            input.OldGold.Select(o => new OldGoldInput(o.Description, o.MetalType, o.GrossWt, o.LessWt, o.TouchPercent,
                current[fine[o.MetalType].Id].Id, current[fine[o.MetalType].Id].BuyRatePerGram)).ToList(),
            input.Payments), BillRules.V1Assumed);

        bool NotToday(long purityId) => current[purityId].EffectiveFrom.ToIstDate() != today;
        var lines = bill.Lines.Select((line, i) => new InvoiceLineDto(line)
        {
            TagNo = scanned[i].TagNo, PurityCode = scanned[i].PurityCode, RateNotToday = NotToday(line.PurityId),
            ItemName = scanned[i].CategoryName, PurityName = scanned[i].PurityName, Huids = scanned[i].Huids,
        }).ToList();
        var oldGold = bill.OldGold.Select(o => new InvoiceOldGoldDto(o) { RateNotToday = NotToday(fine[o.MetalType].Id) }).ToList();

        // A party's missing state is reported from the rule 46 limit on: the shop can complete the record. A walk-in
        // counts as buying in the branch's state, so for them only StateAssumed tells the counter.
        var buyer = new BillBuyer(customer.Name, customer.Address,
            customer.PartyId is null ? supply.StateCode : customer.StateCode, customer.Gstin, customer.HasPan,
            HasPartyOrPhone: customer.PartyId is not null || customer.Phone is not null);
        // The shop's own details first: they block every post of this branch, not just this bill. Posting refuses them
        // before it claims anything (InvoicePostService step 2); here they are warnings.
        var t = bill.Totals;
        List<AppErrorDetail> problems =
            [.. ShopDetails.Problems(branch), .. BillComplianceChecker.Check(t, input.Payments, buyer, earlierCashToday, settings.Compliance)];
        // An account is a known customer's. The limit itself is checked when posting, under the customer's lock (D24).
        if (input.RestOnUdhaar && customer.PartyId is null && t.PaidTotal < t.NetPayable)
            problems.Add(AppErrors.Detail(MessageCodes.UdhaarNeedsParty, "partyId"));

        var header = new Invoice
        {
            BranchId = context.BranchId, InvoiceDate = today, PartyId = customer.PartyId,
            CustName = customer.Name, CustPhone = customer.Phone, CustAddress = customer.Address,
            CustStateCode = supply.StateCode, CustGstin = customer.Gstin,
            IsInterState = t.IsInterState, TaxRuleVersion = t.TaxRuleVersion,
            TaxableTotal = t.TaxableTotal, CgstTotal = t.CgstTotal, SgstTotal = t.SgstTotal, IgstTotal = t.IgstTotal,
            InvoiceTotal = t.InvoiceTotal, OldGoldTotal = t.OldGoldTotal, RoundOff = t.RoundOff,
            NetPayable = t.NetPayable, PaidTotal = t.PaidTotal, RestOnUdhaar = input.RestOnUdhaar,
        };
        var dto = new InvoiceDto(null, null, DocumentStatus.Draft, null, today, customer.PartyId, customer.Name, customer.Phone,
            customer.Address, supply.StateCode, customer.Gstin, t, lines, oldGold, input.Payments,
            RateNotToday: lines.Any(l => l.RateNotToday) || oldGold.Any(o => o.RateNotToday)) { RestOnUdhaar = input.RestOnUdhaar };
        return new PricedBill(dto, supply.StateAssumed, problems, bill, header);
    }

    /// <summary>Metal → the purity whose buy rate values old gold. None or several: refused, never guessed.</summary>
    private async Task<IReadOnlyDictionary<string, FinePurity>> FinePuritiesAsync(
        IReadOnlyList<OldMetal> oldGold, ClientWriteScope? scope, CancellationToken ct)
    {
        var metals = oldGold.Select(o => o.MetalType).Distinct().ToArray();
        var byMetal = (await invoices.FinePuritiesAsync(metals, scope, ct)).ToLookup(p => p.MetalType);
        foreach (var metal in metals)
        {
            if (byMetal[metal].Count() != 1) AppErrors.BusinessRule(MessageCodes.FinePurityNotSet, new { metal });
        }
        return metals.ToDictionary(m => m, m => byMetal[m].Single());
    }

    /// <summary>The rate in force for every purity on the bill. Names each purity without one.</summary>
    private async Task<IReadOnlyDictionary<long, CurrentRate>> RatesAsync(
        IReadOnlyList<BillableTag> scanned, IReadOnlyList<OldMetal> oldGold, IReadOnlyDictionary<string, FinePurity> fine,
        DateTimeOffset now, ClientWriteScope? scope, CancellationToken ct)
    {
        var needed = scanned.Select((t, i) => (Id: t.PurityId, Code: t.PurityCode, Field: $"lines[{i}].tagId"))
            .Concat(oldGold.Select((o, i) => (Id: fine[o.MetalType].Id, Code: fine[o.MetalType].Code, Field: $"oldGold[{i}].metalType")))
            .DistinctBy(p => p.Id).ToList();
        var current = await rates.CurrentAsync(needed.Select(p => p.Id).ToArray(), context.BranchId, now, scope, ct);

        var errors = new FieldErrors();
        foreach (var p in needed.Where(p => !current.ContainsKey(p.Id))) errors.Add(MessageCodes.RateNotSet, p.Field, new { purity = p.Code });
        errors.ThrowIfAny();
        return current;
    }
}
