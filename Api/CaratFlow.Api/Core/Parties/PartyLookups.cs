using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Core.Lookup;

namespace CaratFlow.Api.Core.Parties;

/// <summary>
/// Party lookups. One unified party master (customers, suppliers, labour and hallmark centres share
/// core.parties), filtered by role per lookup id. Branch-isolated (D2): shared parties (branch NULL)
/// plus the current branch's own.
/// </summary>
[Singleton]
public sealed class PartyLookups : ILookupProvider
{
    private static readonly LookupColumnDef[] Columns =
    [
        new("id", "p.id", "PARTY_ID", "number", 70),
        new("partyCode", "p.party_code", "PARTY_CODE", Width: 110),
        new("name", "p.name", "PARTY_NAME", Width: 220),
        new("phone", "p.phone", "PARTY_PHONE", Width: 120),
        new("city", "p.city", "PARTY_CITY", Width: 120),
        new("stateCode", "p.state_code", "PARTY_STATE_CODE", Width: 70),
        new("gstin", "p.gstin", "PARTY_GSTIN", Width: 150),
    ];

    public IEnumerable<LookupDefinition> Lookups =>
    [
        Party("party.any", null),
        Party("party.customer", "p.is_customer"),
        Party("party.supplier", "p.is_supplier"),
        Party("party.labour", "p.is_labour"),
    ];

    private static LookupDefinition Party(string id, string? role) => new(
        Id: id,
        From: "core.parties p",
        Columns: Columns,
        ValueField: "id",
        ValueType: GridColumnType.Number,
        SearchFields: ["name", "partyCode", "phone"],
        // Enter on a code or a phone number picks the party directly: the counter's fast path.
        ExactFields: ["partyCode", "phone"],
        OrderBy: "p.name, p.id",
        BaseWhere: role,
        ActiveColumn: "p.is_active",
        BranchColumn: "p.branch_id");
}
