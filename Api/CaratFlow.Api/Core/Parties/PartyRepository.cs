using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using Dapper;

namespace CaratFlow.Api.Core.Parties;

[Scoped]
public sealed class PartyRepository(IClientDb db) : BaseRepository<Party, long>(db)
{
    protected override string TableName => "core.parties";
    protected override string KeyColumn => "id";

    protected override IReadOnlyList<string> InsertColumns { get; } =
    [
        "branch_id", "party_code", "name", "trade_name", "phone", "alt_phone", "email", "address", "city", "state_code",
        "is_customer", "is_supplier", "is_labour", "is_hallmark_center", "gstin", "pan_enc", "pan_hmac", "pan_last4",
        "credit_limit_inr", "metal_limit_grams", "is_active",
    ];

    /// <summary>No party_code (a primary key: locked after create) and no branch_id (ownership never moves).</summary>
    protected override IReadOnlyList<string> UpdateColumns { get; } =
    [
        "name", "trade_name", "phone", "alt_phone", "email", "address", "city", "state_code",
        "is_customer", "is_supplier", "is_labour", "is_hallmark_center", "gstin", "pan_enc", "pan_hmac", "pan_last4",
        "credit_limit_inr", "metal_limit_grams", "is_active",
    ];

    protected override long GetKey(Party entity) => entity.Id;

    // Parameter names = column names: BaseRepository writes "col = @col".
    protected override object MapToParameters(Party p) => new
    {
        id = p.Id,
        branch_id = p.BranchId,
        party_code = p.PartyCode,
        name = p.Name,
        trade_name = p.TradeName,
        phone = p.Phone,
        alt_phone = p.AltPhone,
        email = p.Email,
        address = p.Address,
        city = p.City,
        state_code = p.StateCode,
        is_customer = p.IsCustomer,
        is_supplier = p.IsSupplier,
        is_labour = p.IsLabour,
        is_hallmark_center = p.IsHallmarkCenter,
        gstin = p.Gstin,
        pan_enc = p.PanEnc,
        pan_hmac = p.PanHmac,
        pan_last4 = p.PanLast4,
        credit_limit_inr = p.CreditLimitInr,
        metal_limit_grams = p.MetalLimitGrams,
        is_active = p.IsActive,
    };

    /// <summary>The list grid's whitelist: UI field → SQL. Nothing else can be filtered or sorted.</summary>
    public static readonly GridQueryMap ListMap = new(new Dictionary<string, GridColumn>
    {
        ["partyCode"] = new("p.party_code", GridColumnType.Text),
        ["name"] = new("p.name", GridColumnType.Text),
        ["phone"] = new("p.phone", GridColumnType.Text),
        ["city"] = new("p.city", GridColumnType.Text),
        ["gstin"] = new("p.gstin", GridColumnType.Text),
        ["isCustomer"] = new("p.is_customer", GridColumnType.Boolean),
        ["isSupplier"] = new("p.is_supplier", GridColumnType.Boolean),
        ["isLabour"] = new("p.is_labour", GridColumnType.Boolean),
        ["isHallmarkCenter"] = new("p.is_hallmark_center", GridColumnType.Boolean),
        ["isActive"] = new("p.is_active", GridColumnType.Boolean),
    }, defaultOrder: "p.name", tieBreaker: "p.id");

    /// <summary>Branch isolation (D2): shared parties plus this branch's own.</summary>
    private const string Visible = "(p.branch_id IS NULL OR p.branch_id = @cf_branch)";

    public async Task<PagedResult<PartyListItem>> ListAsync(GridQueryRequest query, long branchId, CancellationToken ct)
    {
        var p = new DynamicParameters();
        p.Add("cf_branch", branchId);
        var grid = GridQuerySql.Build(query, ListMap, p);

        await using var conn = await Db.OpenAsync(ct);
        return await conn.QueryPageAsync<PartyListItem>("""
            p.id AS "Id", p.party_code AS "PartyCode", p.name AS "Name", p.phone AS "Phone", p.city AS "City",
            p.gstin AS "Gstin", p.is_customer AS "IsCustomer", p.is_supplier AS "IsSupplier", p.is_labour AS "IsLabour",
            p.is_hallmark_center AS "IsHallmarkCenter", p.is_active AS "IsActive"
            """, "core.parties p", Visible, grid, ct);
    }

    /// <summary>The party if this branch may see it, else null (another branch's party is "not found").</summary>
    public async Task<Party?> GetVisibleAsync(long id, long branchId, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<Party>(new CommandDefinition(
            $"SELECT * FROM core.parties p WHERE p.id = @Id AND {Visible}",
            new { Id = id, cf_branch = branchId }, cancellationToken: ct));
    }

    /// <summary>Codes are unique across ALL branches (the UNIQUE index is global), compared case-insensitively.</summary>
    public async Task<bool> CodeExistsAsync(string code, ClientWriteScope scope, CancellationToken ct) =>
        await scope.Transaction.Connection!.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM core.parties WHERE lower(party_code) = lower(@Code))",
            new { Code = code }, scope.Transaction, cancellationToken: ct));
}
