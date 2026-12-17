using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using Dapper;

namespace CaratFlow.Api.Core.Purities;

/// <summary>Metal purities: one list for the whole client (not branch-owned).</summary>
[Scoped]
public sealed class PurityRepository(IClientDb db) : BaseRepository<Purity, long>(db)
{
    protected override string TableName => "core.metal_purities";
    protected override string KeyColumn => "id";

    protected override IReadOnlyList<string> InsertColumns { get; } =
        ["code", "name", "metal_type", "touch_percent", "is_fine_reference", "is_active"];

    /// <summary>No code: a key, locked after create. Touch and metal are refused by the service (and CFS03) once in use.</summary>
    protected override IReadOnlyList<string> UpdateColumns { get; } =
        ["name", "metal_type", "touch_percent", "is_fine_reference", "is_active"];

    protected override long GetKey(Purity entity) => entity.Id;

    protected override object MapToParameters(Purity p) => new
    {
        id = p.Id,
        code = p.Code,
        name = p.Name,
        metal_type = p.MetalType,
        touch_percent = p.TouchPercent,
        is_fine_reference = p.IsFineReference,
        is_active = p.IsActive,
    };

    public static readonly GridQueryMap ListMap = new(new Dictionary<string, GridColumn>
    {
        ["code"] = new("m.code", GridColumnType.Text),
        ["name"] = new("m.name", GridColumnType.Text),
        ["metalType"] = new("m.metal_type", GridColumnType.Text),
        ["touchPercent"] = new("m.touch_percent", GridColumnType.Number),
        ["isFineReference"] = new("m.is_fine_reference", GridColumnType.Boolean),
        ["isActive"] = new("m.is_active", GridColumnType.Boolean),
    }, defaultOrder: "m.metal_type, m.touch_percent DESC", tieBreaker: "m.id");

    private const string Select = """
        m.id AS "Id", m.code AS "Code", m.name AS "Name", m.metal_type AS "MetalType", m.touch_percent AS "TouchPercent",
        m.is_fine_reference AS "IsFineReference", m.is_active AS "IsActive",
        EXISTS (SELECT 1 FROM inventory.tag t WHERE t.purity_id = m.id) AS "InUse", m.row_version AS "RowVersion"
        """;

    public async Task<PagedResult<PurityDto>> ListAsync(GridQueryRequest query, CancellationToken ct)
    {
        var grid = GridQuerySql.Build(query, ListMap, new DynamicParameters());
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QueryPageAsync<PurityDto>(Select, "core.metal_purities m", null, grid, ct);
    }

    public async Task<PurityDto?> GetDtoAsync(long id, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<PurityDto>(new CommandDefinition(
            $"SELECT {Select} FROM core.metal_purities m WHERE m.id = @Id", new { Id = id }, cancellationToken: ct));
    }

    /// <summary>The stored row, locked for this save (FOR UPDATE), plus whether a tag uses it.</summary>
    public async Task<(Purity Row, bool InUse)?> GetForUpdateAsync(long id, ClientWriteScope scope, CancellationToken ct)
    {
        var conn = scope.Transaction.Connection!;
        var row = await conn.QuerySingleOrDefaultAsync<Purity>(new CommandDefinition(
            "SELECT * FROM core.metal_purities WHERE id = @Id FOR UPDATE", new { Id = id }, scope.Transaction, cancellationToken: ct));
        if (row is null) return null;
        var inUse = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM inventory.tag WHERE purity_id = @Id)", new { Id = id }, scope.Transaction, cancellationToken: ct));
        return (row, inUse);
    }

    public async Task<bool> CodeExistsAsync(string code, ClientWriteScope scope, CancellationToken ct) =>
        await scope.Transaction.Connection!.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM core.metal_purities WHERE lower(code) = lower(@Code))",
            new { Code = code }, scope.Transaction, cancellationToken: ct));
}
