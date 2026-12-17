using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Inventory.Masters;

/// <summary>Row of <c>inventory.item_category</c>: ring, chain, ... with its tag prefix and default making.</summary>
public sealed class ItemCategory : IHasRowVersion
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string MetalType { get; set; } = "";
    public string TagPrefix { get; set; } = "";
    public string? DefaultMakingType { get; set; }
    public decimal? DefaultMakingValue { get; set; }  // NUMERIC(14,4): a rate, a percent or money, by type
    public bool IsActive { get; set; } = true;
    public int? RowVersion { get; set; }
}

public sealed record ItemCategoryDto(
    long Id, string Code, string Name, string MetalType, string TagPrefix, string? DefaultMakingType,
    decimal? DefaultMakingValue, bool IsActive, bool InUse, int RowVersion);

public sealed record ItemCategorySaveItem(
    long? Id, string? Code, string? Name, string? MetalType, string? TagPrefix, string? DefaultMakingType,
    decimal? DefaultMakingValue, bool? IsActive, int? RowVersion);

/// <summary>Row of <c>inventory.stone_type</c>.</summary>
public sealed class StoneType : IHasRowVersion
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string DefaultUnit { get; set; } = StoneUnits.Carat;
    public decimal? DefaultRate { get; set; }          // NUMERIC(12,4) per default unit
    public bool IsActive { get; set; } = true;
    public int? RowVersion { get; set; }
}

public sealed record StoneTypeDto(
    long Id, string Code, string Name, string DefaultUnit, decimal? DefaultRate, bool IsActive, int RowVersion);

public sealed record StoneTypeSaveItem(
    long? Id, string? Code, string? Name, string? DefaultUnit, decimal? DefaultRate, bool? IsActive, int? RowVersion);

/// <summary>How making charges are given: per gram of net weight, a percent of metal value, or a fixed amount.</summary>
public static class MakingTypes
{
    public const string PerGram = "PER_GRAM";
    public const string Percent = "PERCENT";
    public const string Fixed = "FIXED";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { PerGram, Percent, Fixed };
}

/// <summary>Units a stone weight is entered in. 1 carat = 0.2 g exactly.</summary>
public static class StoneUnits
{
    public const string Carat = "CT";
    public const string Gram = "G";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Carat, Gram };
}
