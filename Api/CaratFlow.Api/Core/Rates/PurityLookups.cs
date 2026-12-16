using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Core.Lookup;

namespace CaratFlow.Api.Core.Rates;

/// <summary>Metal purities (AU916, AG999…). Not branch-owned: one list for the whole client.</summary>
[Singleton]
public sealed class PurityLookups : ILookupProvider
{
    public IEnumerable<LookupDefinition> Lookups =>
    [
        new(
            Id: "purity",
            From: "core.metal_purities m",
            Columns:
            [
                new("id", "m.id", "PURITY_ID", "number", 70),
                new("code", "m.code", "PURITY_CODE", Width: 90),
                new("name", "m.name", "PURITY_NAME", Width: 180),
                new("metalType", "m.metal_type", "PURITY_METAL", Width: 90),
                new("touchPercent", "m.touch_percent", "PURITY_TOUCH", "number", 80),
            ],
            ValueField: "id",
            ValueType: GridColumnType.Number,
            SearchFields: ["code", "name"],
            ExactFields: ["code"],
            OrderBy: "m.metal_type, m.touch_percent DESC, m.id",
            ActiveColumn: "m.is_active",
            Params: new Dictionary<string, LookupParamDef> { ["metalType"] = new("m.metal_type", GridColumnType.Text) }),
    ];
}
