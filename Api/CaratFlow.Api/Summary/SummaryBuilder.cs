using CaratFlow.Api.Cash;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Purchases;
using CaratFlow.Api.Sales.Billing;
using CaratFlow.Api.Sales.Invoices;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Summary;

/// <summary>A document a summary counts: its kind (BILL, VOID, CLOSING, COUNT, ESTIMATE, RECEIPT, OPENING, WEIGHING, SENT_OUT, GOLD_BACK, GOLD_USED, PURCHASE, PURCHASE_CANCEL, LINE_CLOSED, SUPPLIER_PAYMENT, SUPPLIER_OPENING, SUPPLIER_RETURN, CREDIT_NOTE, SUPPLIER_MONEY_BACK), id and Indian day.</summary>
public sealed record SummaryItem(string Kind, long Id, DateOnly Day);

/// <summary>
/// Reads one branch's day into a <see cref="SummaryContent"/>. It runs in the caller's REPEATABLE READ transaction, so every
/// number and the list of what was counted come from one snapshot: a bill that commits meanwhile is in none of them, stays
/// "not counted" and is found by the next summary.
/// </summary>
public static class SummaryBuilder
{
    public static async Task<(SummaryContent Content, IReadOnlyList<SummaryItem> Items)> BuildAsync(
        NpgsqlTransaction tx, long branchId, DateOnly startsOn, DateOnly day, decimal discountLimit, bool sending, CancellationToken ct)
    {
        var conn = tx.Connection!;
        CommandDefinition Sql(string sql, object p) => new(sql, p, tx, cancellationToken: ct);

        var earliest = day.AddDays(-SummarySql.LateDays);
        var lo = earliest > startsOn ? earliest : startsOn;
        var items = (await conn.QueryAsync<SummaryItem>(Sql(SummarySql.Uncounted, new
        {
            cf_branch = branchId, lo, day, loAt = lo.StartOfIstDay(), endAt = day.AddDays(1).StartOfIstDay(),
        }))).AsList();

        var today = await BlockAsync(items.Where(i => i.Day == day).ToList(), day, day);
        var before = items.Where(i => i.Day < day).ToList();
        var late = before.Count == 0 ? null : await BlockAsync(before, before.Min(i => i.Day), before.Max(i => i.Day));

        // Counted but not closed (the closings above only hold closed days), and whether there was any cash to count.
        var counted = today.Closings.Count > 0 ? null : (await DayRowsAsync(day)).FirstOrDefault(r => r.ClosingId is null);
        var moved = today.Received.Concat(today.Refunded).Any(m => m.Mode == PaymentModes.Cash)
                    || await conn.ExecuteScalarAsync<bool>(Sql(SummarySql.HasEntries, new { cf_branch = branchId, day }));
        var previous = sending
            ? await conn.QuerySingleOrDefaultAsync<SummaryPrevious>(Sql(SummarySql.Previous, new { cf_branch = branchId, day }))
            : null;

        var gold = await conn.QuerySingleAsync<SummaryOldGoldOpen>(Sql(SummarySql.OldGoldOpen,
            new { cf_branch = branchId, day, longOut = SummaryOldGoldOpen.LongOutDays }));

        var purchases = await conn.QuerySingleAsync<SummaryPurchasesOpen>(Sql(SummarySql.PurchasesOpen,
            new { cf_branch = branchId, day, waiting = SummaryPurchasesOpen.WaitingDays }));

        var waiting = await conn.QuerySingleAsync<SummaryReturnsOpen>(Sql(SummarySql.ReturnsOpen, new { cf_branch = branchId, day, remind = CreditNoteRule.RemindAfterDays }));

        return (new SummaryContent(discountLimit, previous, new SummaryDayCash(moved, counted?.Difference), today, late, gold, purchases, await SuppliersOpenAsync(), waiting), items);

        // The due list's own reading (settled over all branches, then this branch's debts) and its own idea of "soon".
        async Task<SummarySuppliersOpen> SuppliersOpenAsync()
        {
            var cheques = await conn.QuerySingleAsync<(int Count, decimal Amount)>(Sql(SummarySql.ChequesSoon, new { cf_branch = branchId, day, soon = DueWhen.SoonDays }));
            var debts = (await SupplierDues.ReadAsync(advance: false, branchId, text: null, conn, tx, ct))
                .SelectMany(s => s.Account.OpenDebts(branchId, only: branchId)).ToLookup(d => DueWhen.Of(d.PayBy, day), d => d.Due);
            return new(cheques.Count, cheques.Amount, debts[DueWhen.Overdue].Count(), debts[DueWhen.Overdue].Sum(), debts[DueWhen.Soon].Count(), debts[DueWhen.Soon].Sum());
        }

        async Task<List<CashDayRow>> DayRowsAsync(DateOnly d) =>
            (await conn.QueryAsync<CashDayRow>(Sql(CashSql.DayRows, new { cf_branch = branchId, from = d, to = d }))).AsList();

        async Task<SummaryBlock> BlockAsync(List<SummaryItem> block, DateOnly from, DateOnly to)
        {
            long[] Ids(string kind) => block.Where(i => i.Kind == kind).Select(i => i.Id).ToArray();
            var voids = Ids("VOID");
            var bills = Ids("BILL");
            var p = new
            {
                bills, voids, sold = bills.Except(voids).ToArray(), estimates = Ids("ESTIMATE"), counts = Ids("COUNT"), limit = discountLimit,
                receipts = Ids("RECEIPT"), openings = Ids("OPENING"), weighings = Ids("WEIGHING"),
                sentOut = Ids("SENT_OUT"), goldBack = Ids("GOLD_BACK"), goldUsed = Ids("GOLD_USED"),
                purchases = Ids("PURCHASE").Except(Ids("PURCHASE_CANCEL")).ToArray(), purchaseCancels = Ids("PURCHASE_CANCEL"), linesClosed = Ids("LINE_CLOSED"),
                supplierPayments = Ids("SUPPLIER_PAYMENT"), supplierOpenings = Ids("SUPPLIER_OPENING"),
                returns = Ids("SUPPLIER_RETURN"), creditNotes = Ids("CREDIT_NOTE"), moneyBack = Ids("SUPPLIER_MONEY_BACK"), tolerance = ReturnWeights.TolerancePerPiece,
            };

            var sales = await conn.QuerySingleAsync<(int Bills, decimal Net)>(Sql(SummarySql.Sales, p));
            var estimates = await conn.QuerySingleAsync<(int Made, int NeverBilled)>(Sql(SummarySql.Estimates, p));

            var onUdhaar = await conn.QuerySingleAsync<(int Bills, decimal Amount)>(Sql(SummarySql.OnUdhaar, p));
            var openings = await conn.QuerySingleAsync<(int Count, decimal Owed, decimal Advances)>(Sql(SummarySql.Openings, p));
            var udhaar = new SummaryUdhaar(onUdhaar.Bills, onUdhaar.Amount,
                (await conn.QueryAsync<ReceiptTotal>(Sql(SummarySql.UdhaarReceived, p))).Select(r => new ModeTotal(r.Mode, r.In)).ToList(),
                (await conn.QueryAsync<SummaryReceipt>(Sql(SummarySql.ReceiptsToSee, p))).AsList(),
                openings.Count, openings.Owed, openings.Advances,
                (await conn.QueryAsync<SummaryOpening>(Sql(SummarySql.OpeningsCorrected, p))).AsList());

            var bought = await conn.QuerySingleAsync<(int Bills, decimal Amount)>(Sql(SummarySql.Purchases, p));
            var purchases = new SummaryPurchases(bought.Bills, bought.Amount, (await conn.QueryAsync<SummaryPurchaseEvent>(Sql(SummarySql.PurchaseEvents, p))).AsList());

            var opened = await conn.QuerySingleAsync<(int Count, decimal Owed, decimal Advances)>(Sql(SummarySql.SupplierOpenings, p));
            var suppliers = new SummarySuppliers(
                (await conn.QueryAsync<SupplierTotal>(Sql(SummarySql.SuppliersPaid, p))).Select(r => new ModeTotal(r.Mode, r.Out)).ToList(),
                (await conn.QueryAsync<SummarySupplierCash>(Sql(SummarySql.SupplierCash, p))).AsList(), SupplierCashRule.DayLimit,
                (await conn.QueryAsync<SummaryReceipt>(Sql(SummarySql.SuppliersCorrected, p))).AsList(),
                opened.Count, opened.Owed, opened.Advances, (await conn.QueryAsync<SummaryOpening>(Sql(SummarySql.SupplierOpeningsCorrected, p))).AsList());

            var returns = new SummaryReturns(
                (await conn.QueryAsync<SummaryReturn>(Sql(SummarySql.Returns, p))).AsList(),
                (await conn.QueryAsync<SummaryCreditNote>(Sql(SummarySql.CreditNotes, p))).AsList(),
                (await conn.QueryAsync<SupplierTotal>(Sql(SummarySql.MoneyBack, p))).Select(r => new ModeTotal(r.Mode, r.In)).ToList(),
                (await conn.QueryAsync<SummaryReceipt>(Sql(SummarySql.MoneyBackCorrected, p))).AsList());

            // One day at a time, from the day list's own query (D21): what the cash days screen shows for that day.
            var closingIds = Ids("CLOSING").ToHashSet();
            var closings = new List<SummaryClosing>();
            foreach (var d in block.Where(i => i.Kind == "CLOSING").Select(i => i.Day).Distinct().Order())
                closings.AddRange((await DayRowsAsync(d)).Where(r => r.ClosingId is { } id && closingIds.Contains(id))
                    .Select(r => new SummaryClosing(r.BusinessDay, r.FromDay, r.Difference, r.Counts, r.FirstDifference, r.Late, r.ClosedBy)));

            return new SummaryBlock(from, to, sales.Bills, sales.Net,
                (await conn.QueryAsync<MetalWeight>(Sql(SummarySql.SoldWeight, p))).AsList(),
                (await conn.QueryAsync<ModeTotal>(Sql(SummarySql.Received, p))).AsList(),
                (await conn.QueryAsync<ModeTotal>(Sql(SummarySql.Refunded, p))).AsList(),
                (await conn.QueryAsync<SummaryVoid>(Sql(SummarySql.Voids, p))).AsList(),
                closings,
                (await conn.QueryAsync<MetalWeight>(Sql(SummarySql.OldGold, p))).AsList(),
                (await conn.QueryAsync<SummaryDiscount>(Sql(SummarySql.Discounts, p))).AsList(),
                estimates.Made, estimates.NeverBilled,
                (await conn.QueryAsync<SummaryCount>(Sql(SummarySql.Missing, p))).AsList(), udhaar,
                (await conn.QueryAsync<SummaryWeighing>(Sql(SummarySql.Weighings, p))).AsList(),
                (await conn.QueryAsync<SummaryGoldMove>(Sql(SummarySql.GoldMoves, p))).AsList(), purchases, suppliers, returns);
        }
    }
}
