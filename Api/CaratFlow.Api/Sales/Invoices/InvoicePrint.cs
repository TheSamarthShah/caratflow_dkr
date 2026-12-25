using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Ledger;
using Dapper;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// Opening the print of a POSTED or VOID bill (D18 "Printing", migration 115). Records the next copy number and answers
/// it with the bill AS STORED, plus the two groupings a tax invoice prints that the bill does not store: GST per HSN and
/// rate, and the sums of the line columns. Both are sums of stored, already rounded values: the browser does no maths.
/// <para>
/// The copy counts "print opened", not "paper came out": the browser can't tell. A cancelled dialog or a lost answer
/// still uses a copy number, so the next print says "Reprint".
/// </para>
/// </summary>
[Scoped]
public sealed class InvoicePrintService(TransactionRunner transactions, IClientContext context, TimeProvider clock)
{
    public Task<InvoicePrintResponse> PrintAsync(long id, CancellationToken ct) =>
        transactions.ExecuteAsync((scope, token) => PrintAsync(id, scope, token), ct);

    private async Task<InvoicePrintResponse> PrintAsync(long id, ClientWriteScope scope, CancellationToken ct)
    {
        // 1. The bill row, FOR UPDATE (the lock posting takes): a second counter printing the same bill waits here until
        //    this copy is committed, then reads MAX(copy_no) with it. A future void takes the same lock, so a print and
        //    a void queue in order. Another branch's bill reads as missing (D2).
        var stored = await InvoiceRepository.LockAsync(id, context.BranchId, scope, ct);
        if (stored is null) AppErrors.NotFound(MessageCodes.NotFound, new { Id = id });
        if (stored.Status is not (DocumentStatus.Posted or DocumentStatus.Void))
            AppErrors.Conflict(MessageCodes.InvoiceNotPosted, new { Key = id });

        // 2. The bill as stored, on THIS connection and transaction: a second connection while holding the row lock could
        //    empty the pool under load (D18 "Posting", step 5).
        var bill = (await InvoiceRepository.ReadStoredAsync(id, context.BranchId, clock.TodayIst(), scope.Connection, scope.Transaction, ct))!;

        // 3. Posted before migration 113: no seller snapshot, so no tax invoice. Refused BEFORE the insert: no copy is used.
        if (bill.Seller is null) AppErrors.BusinessRule(MessageCodes.InvoiceNoSellerDetails, new { no = bill.InvoiceNo });

        // 4. The next copy. MAX + 1 is safe only because of the lock in step 1; the primary key would refuse a twin.
        var copyNo = await scope.Connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO sales.invoice_print (invoice_id, copy_no, printed_by)
            SELECT @Id, COALESCE(MAX(copy_no), 0) + 1, @User FROM sales.invoice_print WHERE invoice_id = @Id
            RETURNING copy_no
            """, new { Id = id, User = context.UserId }, scope.Transaction, cancellationToken: ct));

        // What was paid of the rest since then (D24). Read only for a bill that has one; the bill's own figures never change.
        var onAccount = await AccountService.OfBillAsync(bill, clock.TodayIst(), scope.Connection, scope.Transaction, ct);
        return new InvoicePrintResponse(copyNo, bill, TaxSummary(bill.Lines), Sums(bill.Lines), onAccount);
    }

    /// <summary>
    /// GST per HSN and rate, ordered by HSN then rate. Sums of the lines' own rounded amounts (each line was rounded once
    /// at pricing, D18 "Rounding points"), so the rows add up to the header totals exactly; nothing is rounded here.
    /// </summary>
    public static IReadOnlyList<TaxSummaryRow> TaxSummary(IEnumerable<InvoiceLineDto> lines) =>
        lines.GroupBy(l => (l.HsnCode, l.CgstPercent, l.SgstPercent, l.IgstPercent))
            .Select(g => new TaxSummaryRow(
                g.Key.HsnCode, g.Key.CgstPercent, g.Key.SgstPercent, g.Key.IgstPercent,
                g.Sum(l => l.TaxableValue), g.Sum(l => l.CgstAmount), g.Sum(l => l.SgstAmount), g.Sum(l => l.IgstAmount)))
            .OrderBy(r => r.HsnCode, StringComparer.Ordinal)
            .ThenBy(r => r.CgstPercent + r.SgstPercent + r.IgstPercent)
            .ToList();

    /// <summary>The total row of the line table. One line is one tagged piece (v1 sells tagged pieces only).</summary>
    public static LineSums Sums(IReadOnlyCollection<InvoiceLineDto> lines) => new(
        lines.Count,
        lines.Sum(l => l.GrossWt), lines.Sum(l => l.StoneWt), lines.Sum(l => l.NetWt),
        lines.Sum(l => l.MetalValue), lines.Sum(l => l.MakingAmount), lines.Sum(l => l.StoneAmount),
        lines.Sum(l => l.DiscountAmount), lines.Sum(l => l.TaxableValue));
}

/// <summary>Answer of <c>POST api/sales/invoices/{id}/print</c>.</summary>
/// <param name="CopyNo">1 = the original for the recipient; 2 and up = reprints.</param>
/// <param name="Bill">The bill as stored at POST: its own seller and customer snapshot, never today's branch or party.</param>
/// <param name="OnAccount">A bill with a rest on udhaar: what was received since, and what is still due today (D24).</param>
public sealed record InvoicePrintResponse(
    int CopyNo, InvoiceDto Bill, IReadOnlyList<TaxSummaryRow> TaxSummary, LineSums Sums, BillOnAccount? OnAccount = null);

/// <summary>One row of the GST summary: an intra-state bill has CGST + SGST, an inter-state one IGST (the others are 0).</summary>
public sealed record TaxSummaryRow(
    string HsnCode, decimal CgstPercent, decimal SgstPercent, decimal IgstPercent,
    decimal TaxableValue, decimal CgstAmount, decimal SgstAmount, decimal IgstAmount);

/// <param name="Pieces">One line per tag, so the number of lines.</param>
public sealed record LineSums(
    int Pieces, decimal GrossWt, decimal StoneWt, decimal NetWt,
    decimal MetalValue, decimal MakingAmount, decimal StoneAmount, decimal DiscountAmount, decimal TaxableValue);
