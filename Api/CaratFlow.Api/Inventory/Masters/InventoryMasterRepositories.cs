using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using Dapper;

namespace CaratFlow.Api.Inventory.Masters;

[Scoped]
public sealed class ItemCategoryRepository(IClientDb db) : BaseRepository<ItemCategory, long>(db)
{
    protected override string TableName => "inventory.item_category";
    protected override string KeyColumn => "id";

    protected override IReadOnlyList<string> InsertColumns { get; } =
        ["code", "name", "metal_type", "tag_prefix", "default_making_type", "default_making_value", "is_active"];

    /// <summary>No code (locked after create).</summary>
    protected override IReadOnlyList<string> UpdateColumns { get; } =
        ["name", "metal_type", "tag_prefix", "default_making_type", "default_making_value", "is_active"];

    protected override long GetKey(ItemCategory entity) => entity.Id;

    protected override object MapToParameters(ItemCategory c) => new
    {
        id = c.Id,
        code = c.Code,
        name = c.Name,
        metal_type = c.MetalType,
        tag_prefix = c.TagPrefix,
        default_making_type = c.DefaultMakingType,
        default_making_value = c.DefaultMakingValue,
        is_active = c.IsActive,
    };

    public static readonly GridQueryMap ListMap = new(new Dictionary<string, GridColumn>
    {
        ["code"] = new("c.code", GridColumnType.Text),
        ["name"] = new("c.name", GridColumnType.Text),
        ["metalType"] = new("c.metal_type", GridColumnType.Text),
        ["tagPrefix"] = new("c.tag_prefix", GridColumnType.Text),
        ["defaultMakingType"] = new("c.default_making_type", GridColumnType.Text),
        ["isActive"] = new("c.is_active", GridColumnType.Boolean),
    }, defaultOrder: "c.name", tieBreaker: "c.id");

    private const string Select = """
        c.id AS "Id", c.code AS "Code", c.name AS "Name", c.metal_type AS "MetalType", c.tag_prefix AS "TagPrefix",
        c.default_making_type AS "DefaultMakingType", c.default_making_value AS "DefaultMakingValue", c.is_active AS "IsActive",
        EXISTS (SELECT 1 FROM inventory.tag t WHERE t.category_id = c.id) AS "InUse", c.row_version AS "RowVersion"
        """;

    public async Task<PagedResult<ItemCategoryDto>> ListAsync(GridQueryRequest query, CancellationToken ct)
    {
        var grid = GridQuerySql.Build(query, ListMap, new DynamicParameters());
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QueryPageAsync<ItemCategoryDto>(Select, "inventory.item_category c", null, grid, ct);
    }

    public async Task<ItemCategoryDto?> GetDtoAsync(long id, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ItemCategoryDto>(new CommandDefinition(
            $"SELECT {Select} FROM inventory.item_category c WHERE c.id = @Id", new { Id = id }, cancellationToken: ct));
    }

    public async Task<(ItemCategory Row, bool InUse)?> GetForUpdateAsync(long id, ClientWriteScope scope, CancellationToken ct)
    {
        var conn = scope.Transaction.Connection!;
        var row = await conn.QuerySingleOrDefaultAsync<ItemCategory>(new CommandDefinition(
            "SELECT * FROM inventory.item_category WHERE id = @Id FOR UPDATE", new { Id = id }, scope.Transaction, cancellationToken: ct));
        if (row is null) return null;
        var inUse = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM inventory.tag WHERE category_id = @Id)", new { Id = id }, scope.Transaction, cancellationToken: ct));
        return (row, inUse);
    }

    public async Task<bool> CodeExistsAsync(string code, ClientWriteScope scope, CancellationToken ct) =>
        await scope.Transaction.Connection!.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM inventory.item_category WHERE lower(code) = lower(@Code))",
            new { Code = code }, scope.Transaction, cancellationToken: ct));
}

[Scoped]
public sealed class StoneTypeRepository(IClientDb db) : BaseRepository<StoneType, long>(db)
{
    protected override string TableName => "inventory.stone_type";
    protected override string KeyColumn => "id";

    protected override IReadOnlyList<string> InsertColumns { get; } = ["code", "name", "default_unit", "default_rate", "is_active"];
    protected override IReadOnlyList<string> UpdateColumns { get; } = ["name", "default_unit", "default_rate", "is_active"];

    protected override long GetKey(StoneType entity) => entity.Id;

    protected override object MapToParameters(StoneType s) => new
    {
        id = s.Id,
        code = s.Code,
        name = s.Name,
        default_unit = s.DefaultUnit,
        default_rate = s.DefaultRate,
        is_active = s.IsActive,
    };

    public static readonly GridQueryMap ListMap = new(new Dictionary<string, GridColumn>
    {
        ["code"] = new("s.code", GridColumnType.Text),
        ["name"] = new("s.name", GridColumnType.Text),
        ["defaultUnit"] = new("s.default_unit", GridColumnType.Text),
        ["defaultRate"] = new("s.default_rate", GridColumnType.Number),
        ["isActive"] = new("s.is_active", GridColumnType.Boolean),
    }, defaultOrder: "s.name", tieBreaker: "s.id");

    private const string Select = """
        s.id AS "Id", s.code AS "Code", s.name AS "Name", s.default_unit AS "DefaultUnit", s.default_rate AS "DefaultRate",
        s.is_active AS "IsActive", s.row_version AS "RowVersion"
        """;

    public async Task<PagedResult<StoneTypeDto>> ListAsync(GridQueryRequest query, CancellationToken ct)
    {
        var grid = GridQuerySql.Build(query, ListMap, new DynamicParameters());
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QueryPageAsync<StoneTypeDto>(Select, "inventory.stone_type s", null, grid, ct);
    }

    public async Task<StoneTypeDto?> GetDtoAsync(long id, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<StoneTypeDto>(new CommandDefinition(
            $"SELECT {Select} FROM inventory.stone_type s WHERE s.id = @Id", new { Id = id }, cancellationToken: ct));
    }

    public async Task<StoneType?> GetForUpdateAsync(long id, ClientWriteScope scope, CancellationToken ct) =>
        await scope.Transaction.Connection!.QuerySingleOrDefaultAsync<StoneType>(new CommandDefinition(
            "SELECT * FROM inventory.stone_type WHERE id = @Id FOR UPDATE", new { Id = id }, scope.Transaction, cancellationToken: ct));

    public async Task<bool> CodeExistsAsync(string code, ClientWriteScope scope, CancellationToken ct) =>
        await scope.Transaction.Connection!.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM inventory.stone_type WHERE lower(code) = lower(@Code))",
            new { Code = code }, scope.Transaction, cancellationToken: ct));
}
