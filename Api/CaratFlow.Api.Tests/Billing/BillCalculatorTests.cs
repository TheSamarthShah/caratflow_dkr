using System.Text.Json;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Inventory.Tags;
using CaratFlow.Api.Sales.Billing;
using Xunit.Sdk;

namespace CaratFlow.Api.Tests.Billing;

/// <summary>The bill maths alone (no database): ties, rule switches, input errors, and thousands of random bills.</summary>
public sealed class BillCalculatorTests
{
    private static readonly BillTaxRule Gst3 = new(1, "7113", 1.5m, 1.5m, 3m);
    private static readonly BillRules GrossRules = BillRules.V1Assumed with { MakingWeightBasis = MakingWeightBasis.Gross };

    // ---- rounding: exact ties go away from zero -----------------------------------------------------------

    [Fact]
    public void Half_a_paisa_of_metal_and_making_rounds_up()
    {
        var line = Calculate(Line(net: 0.001m, rate: 5m, "PER_GRAM", 25m)).Lines[0];
        Assert.Equal((0.01m, 0.03m), (line.MetalValue, line.MakingAmount)); // 0.005 and 0.025 (banker's: 0.00 and 0.02)
    }

    [Fact]
    public void Percent_making_is_taken_from_the_rounded_metal_value()
    {
        // 0.333 × 1.5 = 0.4995 → 0.50; 49% of 0.50 = 0.245 → 0.25. From the unrounded 0.4995 it would be 0.24.
        var line = Calculate(Line(net: 0.333m, rate: 1.5m, "PERCENT", 49m)).Lines[0];
        Assert.Equal((0.50m, 0.25m), (line.MetalValue, line.MakingAmount));
    }

    [Fact]
    public void Half_a_paisa_of_gst_rounds_up_on_each_tax()
    {
        var line = Calculate(Line(net: 1m, rate: 3m, "FIXED", 0m)).Lines[0]; // 1.5% of 3.00 = 0.045
        Assert.Equal((0.05m, 0.05m, 0m, 3.10m), (line.CgstAmount, line.SgstAmount, line.IgstAmount, line.LineTotal));
    }

    [Fact]
    public void Gst_is_rounded_per_line_then_summed()
    {
        var line = Line(net: 1m, rate: 3m, "FIXED", 0m);
        Assert.Equal(0.15m, Calculate(line, line, line).Totals.CgstTotal); // 1.5% of the 9.00 total would be 0.14
    }

    [Theory] // no GST here, so the bill is the metal value alone
    [InlineData("100.49", "0", "-0.49", "100")]
    [InlineData("100.50", "0", "0.50", "101")]
    [InlineData("101.50", "0", "0.50", "102")]
    [InlineData("100.00", "0", "0", "100")]
    [InlineData("100.00", "200.50", "-0.50", "-101")] // old gold worth more than the bill: away from zero = down
    [InlineData("100.00", "200.49", "0.49", "-100")]
    public void Net_payable_is_rounded_to_the_rupee(string bill, string oldGold, string roundOff, string net)
    {
        var line = Line(net: 1m, rate: decimal.Parse(bill), "FIXED", 0m) with { TaxRule = new(5, "0000", 0m, 0m, 0m) };
        var old = decimal.Parse(oldGold);
        OldGoldInput[] oldGoldLines = old == 0 ? [] : [new("Old", "GOLD", 1m, 0m, 100m, null, old)];
        var result = BillCalculator.Calculate(new BillInput(false, [line], oldGoldLines, []), BillRules.V1Assumed);
        Assert.Equal((decimal.Parse(roundOff), decimal.Parse(net)), (result.Totals.RoundOff, result.Totals.NetPayable));
        BillChecks.AssertSatisfies112(result);
    }

    [Fact]
    public void Without_round_off_the_net_payable_keeps_its_paise()
    {
        var input = new BillInput(false, [Line(net: 1m, rate: 100.49m, "FIXED", 0m)], [], []);
        var totals = BillCalculator.Calculate(input, BillRules.V1Assumed with { Version = "test", RoundOff = RoundOffMode.None }).Totals;
        Assert.Equal((0m, 103.51m), (totals.RoundOff, totals.NetPayable)); // 100.49 + 1.51 + 1.51
    }

    // ---- rules --------------------------------------------------------------------------------------------

    [Fact]
    public void Per_gram_making_uses_net_or_gross_weight_and_the_version_says_which()
    {
        var input = new BillInput(false, [Line(net: 9m, rate: 6000m, "PER_GRAM", 450.5m, stoneWt: 1m)], [], []);
        var net = BillCalculator.Calculate(input, BillRules.V1Assumed);
        var gross = BillCalculator.Calculate(input, GrossRules);
        Assert.Equal(("v1-assumed", 4054.50m), (net.Totals.TaxRuleVersion, net.Lines[0].MakingAmount));
        Assert.Equal(("v1-assumed-gross", 4505.00m), (gross.Totals.TaxRuleVersion, gross.Lines[0].MakingAmount));
        Assert.Equal(net.Lines[0].MetalValue, gross.Lines[0].MetalValue); // metal is always on net weight
    }

    [Fact]
    public void Ids_and_the_scanned_version_pass_through()
    {
        var line = Calculate(Line(1m, 100m, "FIXED", 0m) with { TagRowVersion = 7, DailyRateId = 8, TaxRule = Gst3 with { Id = 9 } }).Lines[0];
        Assert.Equal((1, 7, 8L, 9L, "7113"), ((int)line.LineNo, line.TagRowVersion, line.DailyRateId, line.TaxRuleId, line.HsnCode));
    }

    [Fact]
    public void An_empty_bill_gives_zeros() =>
        Assert.Equal((0m, 0m), (Calculate().Totals.InvoiceTotal, Calculate().Totals.NetPayable));

    // ---- input errors -------------------------------------------------------------------------------------

    [Fact]
    public void A_discount_may_reach_the_making_but_not_pass_it()
    {
        var line = Line(net: 1m, rate: 6000m, "FIXED", 500m);
        Assert.Equal(6000m, Calculate(line with { DiscountAmount = 500m }).Lines[0].TaxableValue);
        AssertRefused(new BillInput(false, [line, line with { DiscountAmount = 500.01m }], [], []),
            (MessageCodes.DiscountExceedsMaking, "lines[1].discountAmount"));
    }

    [Fact]
    public void With_the_whole_line_limit_a_discount_may_reach_metal_stones_and_making()
    {
        var rules = BillRules.V1Assumed with { Version = "test", DiscountLimit = DiscountLimit.WholeLine };
        var line = Line(net: 1m, rate: 6000m, "FIXED", 500m) with { StoneAmount = 100m, DiscountAmount = 6600m };
        Assert.Equal(0m, BillCalculator.Calculate(new BillInput(false, [line], [], []), rules).Lines[0].TaxableValue);

        var tooMuch = new BillInput(false, [line with { DiscountAmount = 6600.01m }], [], []);
        Assert.Throws<AppException>(() => BillCalculator.Calculate(tooMuch, rules));
    }

    [Fact]
    public void Typed_values_are_refused_not_rounded_and_all_errors_come_at_once() =>
        AssertRefused(
            new BillInput(false,
                [Line(1m, 6000.12345m, "FIXED", 500m) with { DiscountAmount = 0.001m, StoneAmount = -1m }],
                [new OldGoldInput("Old", "GOLD", 1m, 1m, 100.5m, null, 0m), new OldGoldInput("Old", "GOLD", 1.0001m, 0m, 90m, null, 5000m)],
                [new BillPayment(PaymentModes.Cash, 0m)]),
            (MessageCodes.TooManyDecimals, "lines[0].ratePerGram"),
            (MessageCodes.ValueNegative, "lines[0].stoneAmount"),
            (MessageCodes.TooManyDecimals, "lines[0].discountAmount"),
            (MessageCodes.PercentTooHigh, "oldGold[0].touchPercent"),
            (MessageCodes.ValueMustBePositive, "oldGold[0].ratePerGram"),
            (MessageCodes.NetWeightNotPositive, "oldGold[0].grossWt"),
            (MessageCodes.TooManyDecimals, "oldGold[1].grossWt"),
            (MessageCodes.ValueMustBePositive, "payments[0].amount"));

    // ---- random bills -------------------------------------------------------------------------------------

    /// <summary>
    /// 5,000 bills from fixed seeds, so a failure repeats; it prints the seed and the bill. Each must satisfy every
    /// CHECK of 112 and stay within the documented rounding of the same bill calculated without any rounding.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Random_bills_satisfy_112_and_never_drift_past_the_documented_rounding(bool grossMaking)
    {
        var rules = grossMaking ? GrossRules : BillRules.V1Assumed;
        for (var seed = 1; seed <= 2500; seed++)
        {
            var input = RandomBill(new Random(seed));
            try
            {
                var bill = BillCalculator.Calculate(input, rules);
                BillChecks.AssertSatisfies112(bill);
                AssertDrift(input, bill, grossMaking);
                // Pure: the same input gives the same output.
                Assert.Equal(JsonSerializer.Serialize(bill), JsonSerializer.Serialize(BillCalculator.Calculate(input, rules)));
            }
            catch (Exception ex)
            {
                throw new XunitException($"Seed {seed}: {ex.Message}\n{JsonSerializer.Serialize(input)}", ex);
            }
        }
    }

    private static void AssertDrift(BillInput input, BillResult bill, bool grossMaking)
    {
        const decimal halfPaisa = 0.005m, halfMilligram = 0.0005m;
        decimal exactBill = 0, billBound = 0;

        foreach (var (i, l) in input.Lines.Zip(bill.Lines))
        {
            var metal = i.Tag.NetWt * i.RatePerGram;
            // Percent making starts from the rounded metal value, so it also carries that share of the metal's rounding.
            var (making, makingBound) = i.Tag.MakingType switch
            {
                "PER_GRAM" => ((grossMaking ? i.Tag.GrossWt : i.Tag.NetWt) * i.Tag.MakingValue, halfPaisa),
                "PERCENT" => (metal * i.Tag.MakingValue / 100, halfPaisa + halfPaisa * i.Tag.MakingValue / 100),
                _ => (i.Tag.MakingValue, 0m),
            };
            var taxable = metal + making + i.StoneAmount - i.DiscountAmount;
            var taxableBound = halfPaisa + makingBound;
            Within("metal", metal, l.MetalValue, halfPaisa);
            Within("making", making, l.MakingAmount, makingBound);
            Within("taxable", taxable, l.TaxableValue, taxableBound);
            Within("cgst", taxable * l.CgstPercent / 100, l.CgstAmount, halfPaisa + taxableBound * l.CgstPercent / 100);
            Within("sgst", taxable * l.SgstPercent / 100, l.SgstAmount, halfPaisa + taxableBound * l.SgstPercent / 100);
            Within("igst", taxable * l.IgstPercent / 100, l.IgstAmount, halfPaisa + taxableBound * l.IgstPercent / 100);
            var percent = l.CgstPercent + l.SgstPercent + l.IgstPercent;
            exactBill += taxable * (1 + percent / 100);
            billBound += taxableBound * (1 + percent / 100) + halfPaisa * (input.IsInterState ? 1 : 2);
        }
        Within("invoice total", exactBill, bill.Totals.InvoiceTotal, billBound);

        foreach (var (i, o) in input.OldGold.Zip(bill.OldGold))
        {
            var fine = (i.GrossWt - i.LessWt) * i.TouchPercent / 100;
            var amountBound = halfPaisa + halfMilligram * i.RatePerGram; // the fine weight is rounded before it is priced
            Within("old gold fine", fine, o.FineWt, halfMilligram);
            Within("old gold amount", fine * i.RatePerGram, o.Amount, amountBound);
        }
        BillChecks.Check("round-off is at most half a rupee", Math.Abs(bill.Totals.RoundOff) <= 0.5m);
    }

    private static void Within(string what, decimal exact, decimal actual, decimal bound) =>
        BillChecks.Check($"{what}: {actual} within {bound} of {exact}", Math.Abs(actual - exact) <= bound);

    private static BillInput RandomBill(Random r)
    {
        // A value with up to `scale` decimals, often fewer, so exact ties (…5) come up regularly.
        decimal Value(decimal min, decimal max, int scale) =>
            Math.Max(min, Math.Round(min + (max - min) * (decimal)r.NextDouble(), r.Next(scale + 1), MidpointRounding.AwayFromZero));
        T Pick<T>(params T[] values) => values[r.Next(values.Length)];

        var lines = Enumerable.Range(1, r.Next(1, 13)).Select(id =>
        {
            var stoneWt = Pick(0m, Value(0m, 5m, 3));
            var type = Pick("PER_GRAM", "PERCENT", "FIXED");
            var makingValue = type switch { "PER_GRAM" => Value(0m, 2000m, 4), "PERCENT" => Value(0m, 100m, 3), _ => Value(0m, 5000m, 2) };
            var line = Line(Value(0.001m, Pick(1m, 50m, 2000m), 3), Value(0.0001m, Pick(200m, 15000m), 4), type, makingValue,
                stoneWt, Pick(99.9m, 91.6m, 75m, 58.5m, 92.5m), id);

            // A discount up to the making on NET weight (the smaller basis), cut to 2 decimals so it never passes the limit.
            var making = type switch
            {
                "PER_GRAM" => BillChecks.PgRound(line.Tag.NetWt * makingValue, 2),
                "PERCENT" => BillChecks.PgRound(BillChecks.PgRound(line.Tag.NetWt * line.RatePerGram, 2) * makingValue / 100, 2),
                _ => makingValue,
            };
            return line with
            {
                StoneAmount = stoneWt == 0 ? 0 : Value(0m, 50000m, 2),
                DiscountAmount = Pick(0m, decimal.Floor(making * r.Next(101)) / 100),
                TaxRule = Pick(Gst3, Gst3, Gst3, new(2, "9988", 2.5m, 2.5m, 5m), new(3, "9987", 9m, 9m, 18m), new(4, "0000", 0m, 0m, 0m)),
            };
        }).ToList();

        var oldGold = Enumerable.Range(0, r.Next(0, 4)).Select(_ =>
        {
            var less = Pick(0m, Value(0m, 3m, 3));
            return new OldGoldInput("Old", "GOLD", less + Value(0.001m, 100m, 3), less, Value(0.001m, 100m, 3), null, Value(0.0001m, 15000m, 4));
        }).ToList();
        var payments = Enumerable.Range(0, r.Next(0, 3))
            .Select(_ => new BillPayment(Pick(PaymentModes.Cash, PaymentModes.Card), Value(0.01m, 100000m, 2))).ToList();
        return new BillInput(r.Next(2) == 0, lines, oldGold, payments);
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    private static BillLineInput Line(decimal net, decimal rate, string makingType, decimal makingValue,
        decimal stoneWt = 0m, decimal touch = 91.6m, long id = 1) =>
        new(new ClaimedTag(id, $"T{id}", 1, 1, touch, net + stoneWt, stoneWt, net, TagWeights.Fine(net, touch), makingType, makingValue),
            TagRowVersion: 1, DailyRateId: 1, rate, StoneAmount: 0m, DiscountAmount: 0m, Gst3);

    private static BillResult Calculate(params BillLineInput[] lines)
    {
        var bill = BillCalculator.Calculate(new BillInput(false, lines, [], []), BillRules.V1Assumed);
        BillChecks.AssertSatisfies112(bill);
        return bill;
    }

    private static void AssertRefused(BillInput input, params (string Code, string Field)[] expected)
    {
        var ex = Assert.Throws<AppException>(() => BillCalculator.Calculate(input, BillRules.V1Assumed));
        Assert.Equal(422, ex.StatusCode);
        Assert.Equal(expected.Order(), ex.Errors.Select(e => (e.MessageCode, e.Field!)).Order());
    }
}
