using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Core.Purities;

/// <summary>Row of <c>core.metal_purities</c>.</summary>
public sealed class Purity : IHasRowVersion
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string MetalType { get; set; } = "";
    public decimal TouchPercent { get; set; }      // NUMERIC(6,3): a percent, not a weight
    public bool IsFineReference { get; set; }
    public bool IsActive { get; set; } = true;
    public int? RowVersion { get; set; }
}

/// <summary>One purity as the list and the form show it. <c>InUse</c>: a tag uses it, so touch and metal are locked.</summary>
public sealed record PurityDto(
    long Id, string Code, string Name, string MetalType, decimal TouchPercent, bool IsFineReference, bool IsActive,
    bool InUse, int RowVersion);

public sealed record PuritySaveItem(
    long? Id, string? Code, string? Name, string? MetalType, decimal? TouchPercent, bool IsFineReference, bool? IsActive,
    int? RowVersion);

/// <summary>The metals a purity or an item category can be.</summary>
public static class MetalTypes
{
    public const string Gold = "GOLD";
    public const string Silver = "SILVER";
    public const string Platinum = "PLATINUM";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Gold, Silver, Platinum };
}
