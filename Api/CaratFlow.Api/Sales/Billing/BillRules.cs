namespace CaratFlow.Api.Sales.Billing;

/// <summary>The weight a PER_GRAM making charge is multiplied by.</summary>
public enum MakingWeightBasis { Net, Gross }

/// <summary>What a line's discount may not exceed.</summary>
public enum DiscountLimit { Making, WholeLine }

public enum RoundOffMode { NearestRupee, None }

/// <summary>
/// Every bill rule nobody has confirmed yet, in one place. "CA Qn" = sheet "Questions for CA" in docs/golden-invoices.xlsx.
/// When an answer arrives: change this record (with a NEW <see cref="Version"/>) and the golden bills.
/// <para>
/// Rules that are not a setting, because migration 112 stores bills this way or the alternative is not defined yet.
/// A different answer here needs more than this record (table in docs/decisions.md, D18):
/// </para>
/// <list type="bullet">
/// <item>CA Q1, Q3: ONE GST rate on metal + making + stones, after discount. The percentage itself comes from the
/// line's tax rule, never from here. 5% on making = migration (a line stores one rate).</item>
/// <item>CA Q2: old gold comes off AFTER GST; it is not a discount on the taxable value. Before GST = code, once we
/// know how it is split across the lines.</item>
/// <item>CA Q5: the discount comes off BEFORE GST. After GST = migration.</item>
/// <item>CA Q10: GST is rounded on each line, then summed. Rounded once per bill = migration.</item>
/// <item>Jeweller: old gold value = round(fine_wt * fine buy rate, 2). Open: fine_wt is 100% pure metal, but a "24K"
/// rate is usually for 999 (99.9%), which overpays by 0.1%. Must the rate be converted, or is that the custom?</item>
/// <item>Jeweller: PERCENT making is a percentage of the metal value only, without stones.</item>
/// </list>
/// </summary>
public sealed record BillRules
{
    public static readonly BillRules V1Assumed = new() { Version = "v1-assumed" };

    /// <summary>Names every rule in this file except <see cref="MakingWeightBasis"/>, which each shop chooses.</summary>
    public required string Version { get; init; }

    /// <summary>Jeweller: is per-gram making charged on net or on gross weight? A shop setting; default net.</summary>
    public MakingWeightBasis MakingWeightBasis { get; init; } = MakingWeightBasis.Net;

    /// <summary>CA Q5: can the discount be shown against making only? Assumed yes, so it can't exceed the making.</summary>
    public DiscountLimit DiscountLimit { get; init; } = DiscountLimit.Making;

    /// <summary>CA Q5: how should the round-off appear? Assumed: net payable to the nearest rupee, half away from zero.</summary>
    public RoundOffMode RoundOff { get; init; } = RoundOffMode.NearestRupee;

    /// <summary>
    /// Stored on the bill (<c>tax_rule_version</c>, 20 characters). A line says PER_GRAM but not on which weight, so the
    /// version must say it, or a posted bill can't be explained later.
    /// This works for ONE switch. When a second shop setting affects the maths, store a snapshot of the rules profile
    /// with the bill instead of combining more names here.
    /// </summary>
    public string StoredVersion => MakingWeightBasis == MakingWeightBasis.Gross ? $"{Version}-gross" : Version;
}
