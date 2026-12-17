using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Core.Lookup;

namespace CaratFlow.Api.Inventory.Masters;

/// <summary>
/// Lookups of the tag screen. Client-wide masters (no branch). A category pick also brings its metal (to filter the
/// purity lookup) and default making; a stone type pick its default unit and rate.
/// </summary>
[Singleton]
public sealed class InventoryLookups : ILookupProvider
{
    public IEnumerable<LookupDefinition> Lookups =>
    [
        new(
            Id: "inventory.category",
            From: "inventory.item_category c",
            Columns:
            [
                new("id", "c.id", "CATEGORY_ID", "number", 70),
                new("code", "c.code", "CATEGORY_CODE", Width: 100),
                new("name", "c.name", "CATEGORY_NAME", Width: 180),
                new("metalType", "c.metal_type", "CATEGORY_METAL", Width: 90),
                new("tagPrefix", "c.tag_prefix", "CATEGORY_TAG_PREFIX", Width: 80),
                new("defaultMakingType", "c.default_making_type", "CATEGORY_MAKING_TYPE", Width: 100),
                new("defaultMakingValue", "c.default_making_value", "CATEGORY_MAKING_VALUE", "number", 100),
            ],
            ValueField: "id",
            ValueType: GridColumnType.Number,
            SearchFields: ["code", "name"],
            ExactFields: ["code"],
            OrderBy: "c.name, c.id",
            ActiveColumn: "c.is_active"),
        new(
            Id: "inventory.stoneType",
            From: "inventory.stone_type s",
            Columns:
            [
                new("id", "s.id", "STONE_TYPE_ID", "number", 70),
                new("code", "s.code", "STONE_TYPE_CODE", Width: 90),
                new("name", "s.name", "STONE_TYPE_NAME", Width: 160),
                new("defaultUnit", "s.default_unit", "STONE_TYPE_UNIT", Width: 70),
                new("defaultRate", "s.default_rate", "STONE_TYPE_RATE", "number", 100),
            ],
            ValueField: "id",
            ValueType: GridColumnType.Number,
            SearchFields: ["code", "name"],
            ExactFields: ["code"],
            OrderBy: "s.name, s.id",
            ActiveColumn: "s.is_active"),
    ];
}
