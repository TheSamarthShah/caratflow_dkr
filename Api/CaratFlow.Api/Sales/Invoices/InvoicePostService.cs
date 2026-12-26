using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Ledger;
using CaratFlow.Api.Sales.Billing;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// Turns a DRAFT into a POSTED bill, once (D18). The request names only the draft; everything is read and priced here,
/// in ONE transaction.
/// <para>
/// LOCK ORDER, the same for every post, so two posts can never wait for each other in a circle:
/// draft row → branch row (shared) → the customer's row, only with a rest on udhaar (D24) → cash: party, then phone → tags by
/// id → the branch's number series.
/// Don't take one earlier or add one without checking this order; the series comes last because every counter of the
/// branch waits for it.
/// </para>
/// </summary>
[Scoped]
public sealed class InvoicePostService(
    InvoiceRepository invoices, InvoicePricer pricer, TagStockService stock, TagQueries tags, TransactionRunner transactions,
    AccountService accounts, IUserAccessService access, IClientContext context, TimeProvider clock)
{
    /// <summary>
    /// Posting a bill that is already POSTED returns that bill with <c>AlreadyPosted</c>, never a second one: the first
    /// answer may have been lost, or Enter pressed twice.
    /// </summary>
    public async Task<PostInvoiceResponse> PostAsync(long id, int? rowVersion, CancellationToken ct)
    {
        if (rowVersion is null) AppErrors.Validation(MessageCodes.FieldRequired, field: "rowVersion");

        // The check at COMMIT (CFV01-03) fails inside ExecuteAsync, outside any repository: GlobalExceptionHandler maps it.
        var alreadyPosted = await transactions.ExecuteAsync((scope, token) => PostAsync(id, rowVersion.Value, scope, token), ct);

        var bill = await invoices.GetStoredAsync(id, context.BranchId, clock.TodayIst(), ct);
        return new PostInvoiceResponse(bill!, alreadyPosted); // a posted bill is never deleted
    }

    /// <returns>True when the bill was already posted (nothing is written then).</returns>
    private async Task<bool> PostAsync(long id, int rowVersion, ClientWriteScope scope, CancellationToken ct)
    {
        // 1. The draft row. A second post of the same draft waits here, then sees POSTED.
        var stored = await InvoiceRepository.LockAsync(id, context.BranchId, scope, ct);
        if (stored is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        // Before the version check: a retry still carries the draft's version, and posting moved it.
        if (stored.Status == DocumentStatus.Posted) return true;
        if (stored.Status != DocumentStatus.Draft) AppErrors.Conflict(MessageCodes.DocumentPosted, new { Key = id, stored.Status });
        if (stored.RowVersion != rowVersion) AppErrors.Conflict(MessageCodes.ConcurrencyConflict, new { Key = id });
        var draft = (await InvoiceRepository.ReadStoredAsync(id, context.BranchId, clock.TodayIst(), scope.Connection, scope.Transaction, ct))!;

        // 2. The branch: its state decides the tax type, its prefix the number, and the rest is the seller the bill copies.
        //    All read in ONE statement under the FOR SHARE lock this post already takes: a branch save (FOR UPDATE) waits
        //    for this post or this post waits for it, so the bill gets all old or all new details, never a mix.
        //    Refused before the cash locks and the claim: nothing is claimed and no number is taken.
        var branch = await pricer.BranchAsync(scope, ct);
        var shop = ShopDetails.Problems(branch);
        if (shop.Count > 0) throw new AppException(shop, StatusCodes.Status422UnprocessableEntity);
        await InvoiceService.RequireEstimateAsync(draft.EstimateId, context.BranchId, scope, ct);

        // A rest on udhaar (D24): the customer's row is locked before it is read, so the limit, the balance and the phone stay as
        // they are until the commit. The draft's own amounts decide: other amounts are refused as a new price in step 5. A
        // bill paid in full takes no lock and reads no account: it posts exactly as fast as before.
        LockedParty? debtor = null;
        if (draft is { RestOnUdhaar: true, PartyId: { } debtorId } && draft.Totals.PaidTotal < draft.Totals.NetPayable)
        {
            await access.RequireAsync(Permissions.UdhaarGive, ct: ct);
            debtor = await AccountRepository.LockPartyAsync(debtorId, scope, ct);
        }

        // The party is read ONCE, before the cash locks: the phone that is locked must be the phone stored on the bill.
        var customer = draft.PartyId is { } partyId
            ? await pricer.PartyAsync(partyId, scope, ct)
            : InvoicePricer.WalkIn(draft.CustName, draft.CustPhone, draft.CustAddress, draft.CustStateCode);

        // 3. Cash. The locks come first and the sum is a separate statement: under READ COMMITTED each statement sees what
        //    was committed when IT started, so a sum in the locking statement would miss the bill it had waited for.
        var hasCash = draft.Payments.Any(p => p.Mode == PaymentModes.Cash);
        if (hasCash) await InvoiceRepository.LockCashAsync(customer.PartyId, customer.Phone, scope, ct);
        var now = clock.GetUtcNow(); // the one instant of this bill: date, financial year and rates
        var today = now.ToIstDate();
        var earlierCash = hasCash ? await InvoiceRepository.CashTakenAsync(customer.PartyId, customer.Phone, today, scope, ct) : 0m;

        // 4. The tags, at the versions the counter SCANNED. Claiming locks them, so the read after it is final.
        await stock.ClaimAsync(draft.Lines.Select(l => new TagClaim(l.TagId, l.TagRowVersion)).ToList(),
            DocumentTypes.SalesInvoice, id, scope, ct);
        var claimed = await tags.ForBillingAsync(draft.Lines.Select(l => l.TagId).ToArray(), context.BranchId, scope, ct);

        // 5. Price it again. Matched by tag id: the claim works in id order, the lines keep the scan order.
        var input = new PricingInput(
            draft.Lines.Select(l => new ScannedLine(l.TagId, l.TagRowVersion, l.DiscountAmount)).ToList(),
            draft.OldGold.Select(o => new OldMetal(o.Description, o.MetalType, o.GrossWt, o.LessWt, o.TouchPercent)).ToList(),
            draft.Payments, draft.RestOnUdhaar);
        var priced = await pricer.PriceAsync(input, customer, branch, draft.Lines.Select(l => claimed[l.TagId]).ToList(), now, earlierCash, scope, ct);

        // The customer pays what they were shown. Checked first: after a price change the payments can't match either.
        if (!SamePrice(draft, priced.Bill))
        {
            AppErrors.Conflict(MessageCodes.BillPriceChanged,
                new { oldNet = draft.Totals.NetPayable, newNet = priced.Bill.Totals.NetPayable });
        }
        RefuseProblems(priced);
        var totals = priced.Bill.Totals;
        if (totals.PaidTotal < totals.NetPayable) // RefuseProblems let it pass: on udhaar, by a known customer (locked above)
        {
            await accounts.ChargeBillAsync(id, debtor!, totals.NetPayable - totals.PaidTotal,
                draft.Payments.Where(p => p.Mode == PaymentModes.Cash).Sum(p => p.Amount), today, scope, ct);
        }

        // 6. Everything under the header while it is still DRAFT: the D6 guard refuses lines under a POSTED one.
        priced.Header.Id = id;
        priced.Header.RowVersion = rowVersion;
        var changes = new SaveObj<Invoice>();
        changes.Update.Add(priced.Header);
        await invoices.SaveAsync(changes, scope, ct);
        await InvoiceRepository.WriteSellerAsync(id, branch, scope, ct);
        await InvoiceRepository.ReplaceChildrenAsync(id, priced.Result, draft.Payments, scope, ct,
            priced.Bill.Lines.Select(l => new LineNames(l.ItemName, l.PurityName, l.Huids)).ToList());

        // 7. The number, then the status in the LAST statement. A rollback, also at COMMIT, gives the number back.
        var year = today.FiscalYear();
        var number = await InvoiceRepository.NextNumberAsync(context.BranchId, year, scope, ct);
        if (number is null) AppErrors.BusinessRule(MessageCodes.InvoiceSeriesFull, new { branch = branch.Name });
        var invoiceNo = $"{branch.InvoicePrefix}/{year % 100:D2}{(year + 1) % 100:D2}/{number:D6}";
        // posted_at is the same instant as invoice_date and the rates: `now`, read once above.
        await InvoiceRepository.SetPostedAsync(id, invoiceNo, year, now, context.UserId, scope, ct);
        return false;
    }

    /// <summary>
    /// Every weight, rate, percentage, amount and total as the counter saved it, and the same kind of tax. Not compared:
    /// which rate or tax rule ROW they came from, the rules version's name, and display texts (names, the seller: a new
    /// shop name is not a new price). The shop enters its rate every morning; the same rate again must not refuse the
    /// drafts held overnight. KEEP IN STEP with the counter's samePrice (bill-model.ts): both ignore exactly the same fields.
    /// </summary>
    private static bool SamePrice(InvoiceDto shown, InvoiceDto now) =>
        shown.Totals with { TaxRuleVersion = "" } == now.Totals with { TaxRuleVersion = "" }
        && shown.Lines.Select(Price).SequenceEqual(now.Lines.Select(Price))
        && shown.OldGold.Select(PriceOfOld).SequenceEqual(now.OldGold.Select(PriceOfOld));

    // Records compare by value, and decimals by amount (1.5 = 1.50), so blanking the rest compares what is left.
    private static InvoiceLineDto Price(InvoiceLineDto line) =>
        line with
        {
            DailyRateId = 0, TaxRuleId = 0, HsnCode = "", TagNo = "", PurityCode = "", RateNotToday = false,
            ItemName = null, PurityName = null, Huids = null, // a renamed category or purity is not a new price
        };

    private static InvoiceOldGoldDto PriceOfOld(InvoiceOldGoldDto line) => line with { DailyRateId = null, RateNotToday = false, Description = "" };

    /// <summary>
    /// Reports everything at once. Paid in full, unless the counter put the rest on the customer's account (D24): an amount
    /// that is only mistyped must not become a debt. Never more than the bill.
    /// </summary>
    private static void RefuseProblems(PricedBill priced)
    {
        var errors = new List<AppErrorDetail>(priced.Problems);
        var t = priced.Bill.Totals;
        if (t.NetPayable < 0)
            errors.Add(AppErrors.Detail(MessageCodes.OldGoldExceedsBill, "oldGold", new { excess = -t.NetPayable }));
        else if (t.PaidTotal > t.NetPayable || (t.PaidTotal < t.NetPayable && !priced.Bill.RestOnUdhaar))
            errors.Add(AppErrors.Detail(MessageCodes.BillNotFullyPaid, "payments", new { net = t.NetPayable, paid = t.PaidTotal }));
        if (errors.Count > 0) AppErrors.ValidationMany(errors);
    }
}
