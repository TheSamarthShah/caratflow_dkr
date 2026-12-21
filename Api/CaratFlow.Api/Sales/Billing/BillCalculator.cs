using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Inventory.Masters;
using CaratFlow.Api.Inventory.Tags;

namespace CaratFlow.Api.Sales.Billing;

/// <summary>
/// The bill maths (D18). Pure: no I/O, no clock, no DI; the same input always gives the same output.
/// <para>
/// Rounding (D5), always half away from zero. These are ALL the rounding points; each value is rounded once and later
/// steps use the rounded value:
/// </para>
/// <list type="number">
/// <item>metal value = round(net × rate, 2)</item>
/// <item>making: per gram = round(weight × value, 2); percent = round(ROUNDED metal value × percent / 100, 2); fixed = as typed</item>
/// <item>CGST = round(taxable × percent / 100, 2)</item>
/// <item>SGST, the same</item>
/// <item>IGST, the same</item>
/// <item>old gold fine weight = round(net × touch / 100, 3)</item>
/// <item>old gold amount = round(ROUNDED fine × rate, 2)</item>
/// <item>net payable = round(invoice total − old gold, 0)</item>
/// </list>
/// Everything else is exact: tag weights are copied, taxable values, line totals and round-off are sums and differences,
/// and header totals are sums of the rounded line values.
/// </summary>
public static class BillCalculator
{
    /// <summary>
    /// Throws one 422 listing every input error (field paths like <c>lines[0].discountAmount</c>). An empty bill gives
    /// zeros, so a screen can preview while the bill is being built; the POST check refuses it (CFV02).
    /// </summary>
    public static BillResult Calculate(BillInput input, BillRules rules)
    {
        var errors = new FieldErrors();
        var lines = input.Lines.Select((l, i) => Line(l, i, input.IsInterState, rules, errors)).ToList();
        var oldGold = input.OldGold.Select((o, i) => OldGold(o, i, errors)).ToList();
        for (var i = 0; i < input.Payments.Count; i++) Positive(errors, $"payments[{i}].amount", input.Payments[i].Amount, 14, 2);
        errors.ThrowIfAny();

        // Sums of rounded values: exact.
        var taxable = lines.Sum(l => l.TaxableValue);
        var cgst = lines.Sum(l => l.CgstAmount);
        var sgst = lines.Sum(l => l.SgstAmount);
        var igst = lines.Sum(l => l.IgstAmount);
        var invoiceTotal = taxable + cgst + sgst + igst;
        var oldGoldTotal = oldGold.Sum(o => o.Amount);

        var beforeRoundOff = invoiceTotal - oldGoldTotal;
        var netPayable = rules.RoundOff switch
        {
            RoundOffMode.NearestRupee => Round(beforeRoundOff, 0),
            RoundOffMode.None => beforeRoundOff,
            _ => throw new ArgumentOutOfRangeException(nameof(rules), rules.RoundOff, "Unknown round-off mode."),
        };

        return new BillResult(
            new BillTotals(input.IsInterState, rules.StoredVersion, taxable, cgst, sgst, igst, invoiceTotal, oldGoldTotal,
                RoundOff: netPayable - beforeRoundOff, netPayable, PaidTotal: input.Payments.Sum(p => p.Amount)),
            lines, oldGold);
    }

    private static BillLine Line(BillLineInput input, int index, bool interState, BillRules rules, FieldErrors errors)
    {
        var (tag, tax, path) = (input.Tag, input.TaxRule, $"lines[{index}]");
        Positive(errors, $"{path}.ratePerGram", input.RatePerGram, 12, 4);
        errors.Decimal($"{path}.stoneAmount", input.StoneAmount, 14, 2);
        errors.Decimal($"{path}.discountAmount", input.DiscountAmount, 14, 2);

        var metal = Round(tag.NetWt * input.RatePerGram, 2);
        var making = MakingAmount(tag, metal, rules);

        var beforeDiscount = metal + making + input.StoneAmount;
        var maxDiscount = rules.DiscountLimit == DiscountLimit.Making ? making : beforeDiscount;
        if (input.DiscountAmount > maxDiscount)
        {
            errors.Add(MessageCodes.DiscountExceedsMaking, $"{path}.discountAmount", new { max = maxDiscount });
        }
        var taxable = beforeDiscount - input.DiscountAmount;

        // A line is taxed CGST + SGST or IGST, never both; the unused percentages are stored as 0.
        var (cgstPct, sgstPct, igstPct) = interState ? (0m, 0m, tax.IgstPercent) : (tax.CgstPercent, tax.SgstPercent, 0m);
        var cgst = Percent(taxable, cgstPct);
        var sgst = Percent(taxable, sgstPct);
        var igst = Percent(taxable, igstPct);

        return new BillLine((short)(index + 1), tag.Id, input.TagRowVersion, tag.PurityId, tag.TouchPercent, tax.HsnCode,
            tag.GrossWt, tag.StoneWt, tag.NetWt, tag.FineWt,
            input.DailyRateId, input.RatePerGram, metal,
            tag.MakingType, tag.MakingValue, making,
            input.StoneAmount, input.DiscountAmount, taxable,
            tax.Id, cgstPct, sgstPct, igstPct, cgst, sgst, igst, taxable + cgst + sgst + igst);
    }

    private static decimal MakingAmount(ClaimedTag tag, decimal metalValue, BillRules rules) => tag.MakingType switch
    {
        MakingTypes.PerGram => Round((rules.MakingWeightBasis == MakingWeightBasis.Gross ? tag.GrossWt : tag.NetWt) * tag.MakingValue, 2),
        MakingTypes.Percent => Percent(metalValue, tag.MakingValue),
        MakingTypes.Fixed => tag.MakingValue, // 2 decimals at most (ck_tag_making)
        _ => throw new ArgumentException($"Tag {tag.Id} has the unknown making type '{tag.MakingType}'.", nameof(tag)),
    };

    private static OldGoldLine OldGold(OldGoldInput input, int index, FieldErrors errors)
    {
        var path = $"oldGold[{index}]";
        Positive(errors, $"{path}.grossWt", input.GrossWt, 12, 3);
        errors.Decimal($"{path}.lessWt", input.LessWt, 12, 3);
        Positive(errors, $"{path}.touchPercent", input.TouchPercent, 6, 3);
        if (input.TouchPercent > 100) errors.Add(MessageCodes.PercentTooHigh, $"{path}.touchPercent");
        Positive(errors, $"{path}.ratePerGram", input.RatePerGram, 12, 4);

        var net = TagWeights.Net(input.GrossWt, input.LessWt);
        if (net <= 0 && !errors.Has($"{path}.grossWt")) errors.Add(MessageCodes.NetWeightNotPositive, $"{path}.grossWt");
        var fine = TagWeights.Fine(net, input.TouchPercent); // the same rounding as a tag's fine weight
        return new OldGoldLine((short)(index + 1), input.Description, input.MetalType, input.GrossWt, input.LessWt, net,
            input.TouchPercent, fine, input.DailyRateId, input.RatePerGram, Round(fine * input.RatePerGram, 2));
    }

    private static decimal Percent(decimal amount, decimal percent) => Round(amount * percent / 100m, 2);

    private static decimal Round(decimal value, int decimals) => Math.Round(value, decimals, MidpointRounding.AwayFromZero);

    private static void Positive(FieldErrors errors, string field, decimal value, int precision, int scale)
    {
        if (value == 0) errors.Add(MessageCodes.ValueMustBePositive, field);
        else errors.Decimal(field, value, precision, scale);
    }
}
