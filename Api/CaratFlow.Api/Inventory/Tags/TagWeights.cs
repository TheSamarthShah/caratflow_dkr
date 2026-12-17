using CaratFlow.Api.Inventory.Masters;

namespace CaratFlow.Api.Inventory.Tags;

/// <summary>
/// The weight math of a tag, in one place (D5: grams, 3 decimals; round each line, then sum; half away from zero).
/// The database repeats the same rules as CHECKs (migration 110), and the tag screen the same formulas with
/// Decimal, so the three never disagree. Exactly three roundings exist, nothing else is rounded:
/// <list type="number">
/// <item>a carat stone line → grams: <c>round(ct × 0.2, 3)</c>, per line;</item>
/// <item>fine weight: <c>round(net × touch / 100, 3)</c>, once;</item>
/// <item>a stone line's amount: <c>round(weight × rate, 2)</c>, per line (money).</item>
/// </list>
/// Stone weight is the SUM of the already rounded line grams, and net = gross − stone is exact.
/// User input is never rounded: the service refuses a 4th decimal before it gets here.
/// </summary>
public static class TagWeights
{
    /// <summary>1 carat = 200 mg, exactly.</summary>
    public const decimal GramsPerCarat = 0.2m;

    /// <summary>
    /// A stone line's grams. A 3-decimal carat value × 0.2 ends in an even 4th decimal (0.0026, 0.0024), so this
    /// rounding never meets an exact tie; AwayFromZero is still spelled out, as everywhere.
    /// </summary>
    public static decimal LineGrams(decimal weight, string unit) =>
        unit == StoneUnits.Carat ? Math.Round(weight * GramsPerCarat, 3, MidpointRounding.AwayFromZero) : weight;

    /// <summary>A priced stone line's amount (money, 2 decimals). Null rate = the amount is typed in.</summary>
    public static decimal? LineAmount(decimal weight, decimal? rate) =>
        rate is { } r ? Math.Round(weight * r, 2, MidpointRounding.AwayFromZero) : null;

    /// <summary>Stone weight: the sum of the ROUNDED line grams (not the grams of the summed carats).</summary>
    public static decimal StoneWeight(IEnumerable<decimal> lineGrams) => lineGrams.Sum();

    /// <summary>Net = gross − stone. Exact (both have 3 decimals). The caller refuses net ≤ 0.</summary>
    public static decimal Net(decimal gross, decimal stone) => gross - stone;

    /// <summary>Fine (pure metal) weight: rounded once, half away from zero. 0.125 g @ 91.6 = 0.1145 → 0.115.</summary>
    public static decimal Fine(decimal net, decimal touchPercent) =>
        Math.Round(net * touchPercent / 100m, 3, MidpointRounding.AwayFromZero);
}
