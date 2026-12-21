using CaratFlow.Api.Sales.Billing;
using Xunit.Sdk;

namespace CaratFlow.Api.Tests.Billing;

/// <summary>
/// The CHECK constraints of migration 112 (and the sums its COMMIT check compares), asserted on a calculated bill.
/// It rounds with its own code, not Math.Round, so a rounding mistake in the calculator can't hide in both.
/// </summary>
internal static class BillChecks
{
    /// <summary>PostgreSQL's round(numeric): half away from zero.</summary>
    public static decimal PgRound(decimal value, int scale)
    {
        var factor = 1m;
        for (var i = 0; i < scale; i++) factor *= 10;
        return Math.Sign(value) * decimal.Floor(Math.Abs(value) * factor + 0.5m) / factor;
    }

    public static void AssertSatisfies112(BillResult bill)
    {
        foreach (var l in bill.Lines)
        {
            var at = $"line {l.LineNo}: ";
            Check(at + "line_no", l.LineNo > 0);
            Check(at + "touch", l.TouchPercent is > 0 and <= 100);
            Check(at + "weights", l is { GrossWt: > 0, StoneWt: >= 0, NetWt: > 0 });
            Check(at + "rate", l.RatePerGram > 0);
            Check(at + "not negative", l is
            {
                MakingValue: >= 0, MakingAmount: >= 0, StoneAmount: >= 0, DiscountAmount: >= 0, TaxableValue: >= 0,
                CgstPercent: >= 0, SgstPercent: >= 0, IgstPercent: >= 0,
            });
            Equal(at + "ck_line_net", l.GrossWt - l.StoneWt, l.NetWt);
            Equal(at + "ck_line_fine", PgRound(l.NetWt * l.TouchPercent / 100, 3), l.FineWt);
            Equal(at + "ck_line_metal", PgRound(l.NetWt * l.RatePerGram, 2), l.MetalValue);
            Check(at + "ck_line_making_fixed", l.MakingType != "FIXED" || l.MakingAmount == l.MakingValue);
            Check(at + "ck_line_tax_kind", l.IgstPercent == 0 || (l.CgstPercent == 0 && l.SgstPercent == 0));
            Equal(at + "ck_line_cgst", PgRound(l.TaxableValue * l.CgstPercent / 100, 2), l.CgstAmount);
            Equal(at + "ck_line_sgst", PgRound(l.TaxableValue * l.SgstPercent / 100, 2), l.SgstAmount);
            Equal(at + "ck_line_igst", PgRound(l.TaxableValue * l.IgstPercent / 100, 2), l.IgstAmount);
            Equal(at + "ck_line_total", l.TaxableValue + l.CgstAmount + l.SgstAmount + l.IgstAmount, l.LineTotal);
            // Not a CHECK in 112 (the step order is C#'s job): the v1 rule for the taxable value.
            Equal(at + "taxable", l.MetalValue + l.MakingAmount + l.StoneAmount - l.DiscountAmount, l.TaxableValue);
            Scale(at + "weights", 3, l.GrossWt, l.StoneWt, l.NetWt, l.FineWt);
            Scale(at + "money", 2, l.MetalValue, l.MakingAmount, l.StoneAmount, l.DiscountAmount, l.TaxableValue,
                l.CgstAmount, l.SgstAmount, l.IgstAmount, l.LineTotal);
        }
        Check("UNIQUE line_no", bill.Lines.Select(l => l.LineNo).Distinct().Count() == bill.Lines.Count);

        foreach (var o in bill.OldGold)
        {
            var at = $"old gold {o.LineNo}: ";
            Check(at + "weights", o is { GrossWt: > 0, LessWt: >= 0, NetWt: > 0, RatePerGram: > 0, TouchPercent: > 0 and <= 100 });
            Equal(at + "ck_old_gold_net", o.GrossWt - o.LessWt, o.NetWt);
            Equal(at + "ck_old_gold_fine", PgRound(o.NetWt * o.TouchPercent / 100, 3), o.FineWt);
            Equal(at + "ck_old_gold_amount", PgRound(o.FineWt * o.RatePerGram, 2), o.Amount);
            Scale(at + "weights", 3, o.GrossWt, o.LessWt, o.NetWt, o.FineWt);
            Scale(at + "amount", 2, o.Amount);
        }

        var t = bill.Totals;
        Equal("CFV01 taxable_total", bill.Lines.Sum(l => l.TaxableValue), t.TaxableTotal);
        Equal("CFV01 cgst_total", bill.Lines.Sum(l => l.CgstAmount), t.CgstTotal);
        Equal("CFV01 sgst_total", bill.Lines.Sum(l => l.SgstAmount), t.SgstTotal);
        Equal("CFV01 igst_total", bill.Lines.Sum(l => l.IgstAmount), t.IgstTotal);
        Equal("sum of line totals", bill.Lines.Sum(l => l.LineTotal), t.InvoiceTotal);
        Equal("CFV01 old_gold_total", bill.OldGold.Sum(o => o.Amount), t.OldGoldTotal);
        Equal("ck_invoice_total", t.TaxableTotal + t.CgstTotal + t.SgstTotal + t.IgstTotal, t.InvoiceTotal);
        Check("ck_invoice_tax_kind", t.IsInterState ? t is { CgstTotal: 0, SgstTotal: 0 } : t.IgstTotal == 0);
        Check("round_off", t.RoundOff is > -1 and < 1);
        Check("not negative", t is { TaxableTotal: >= 0, InvoiceTotal: >= 0, OldGoldTotal: >= 0, PaidTotal: >= 0 });
        Check("tax_rule_version VARCHAR(20)", t.TaxRuleVersion.Length <= 20);
        Equal("net_payable", t.InvoiceTotal - t.OldGoldTotal + t.RoundOff, t.NetPayable);
        Scale("totals", 2, t.TaxableTotal, t.InvoiceTotal, t.OldGoldTotal, t.RoundOff, t.NetPayable, t.PaidTotal);
    }

    public static void Check(string what, bool ok)
    {
        if (!ok) throw new XunitException($"{what} does not hold.");
    }

    private static void Equal(string what, decimal expected, decimal actual) =>
        Check($"{what} (expected {expected}, actual {actual})", expected == actual);

    /// <summary>The column would silently round a longer value, so the output must already fit.</summary>
    private static void Scale(string what, int scale, params decimal[] values)
    {
        foreach (var v in values) Equal($"{what}: at most {scale} decimals", PgRound(v, scale), v);
    }
}
