using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Core.Lookup;

namespace CaratFlow.Api.Core.Users;

/// <summary>Active branches (a staff user's home branch). Branches are client-wide, so no branch filter.</summary>
[Singleton]
public sealed class BranchLookups : ILookupProvider
{
    public IEnumerable<LookupDefinition> Lookups =>
    [
        new(
            Id: "branch",
            From: "core.branches b",
            Columns:
            [
                new("id", "b.id", "BRANCH_ID", "number", 70),
                new("code", "b.code", "BRANCH_CODE", Width: 90),
                new("name", "b.name", "BRANCH_NAME", Width: 200),
                new("city", "b.city", "BRANCH_CITY", Width: 120),
            ],
            ValueField: "id",
            ValueType: GridColumnType.Number,
            SearchFields: ["code", "name", "city"],
            ExactFields: ["code"],
            OrderBy: "b.name, b.id",
            ActiveColumn: "b.is_active"),
    ];
}
