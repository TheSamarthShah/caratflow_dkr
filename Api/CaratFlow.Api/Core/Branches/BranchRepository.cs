using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using Dapper;

namespace CaratFlow.Api.Core.Branches;

/// <summary>
/// core.branches. Branches are client-wide (every user may sign in to any active one), so nothing here filters by the
/// signed-in branch. Never deleted (D12): <see cref="BranchService"/> refuses it.
/// </summary>
[Scoped]
public sealed class BranchRepository(IClientDb db) : BaseRepository<Branch, long>(db)
{
    protected override string TableName => "core.branches";
    protected override string KeyColumn => "id";

    /// <summary>Not is_default: only the seed sets it.</summary>
    protected override IReadOnlyList<string> InsertColumns { get; } =
    [
        "code", "name", "legal_name", "gstin", "bis_license_no", "phone", "address", "city", "pincode", "state_code",
        "invoice_prefix", "is_active",
    ];

    /// <summary>No code and no state_code: both are fixed once the branch exists (the state changes only through the CLI).</summary>
    protected override IReadOnlyList<string> UpdateColumns { get; } =
    [
        "name", "legal_name", "gstin", "bis_license_no", "phone", "address", "city", "pincode", "invoice_prefix", "is_active",
    ];

    protected override long GetKey(Branch entity) => entity.Id;

    protected override object MapToParameters(Branch b) => new
    {
        id = b.Id,
        code = b.Code,
        name = b.Name,
        legal_name = b.LegalName,
        gstin = b.Gstin,
        bis_license_no = b.BisLicenseNo,
        phone = b.Phone,
        address = b.Address,
        city = b.City,
        pincode = b.Pincode,
        state_code = b.StateCode,
        invoice_prefix = b.InvoicePrefix,
        is_active = b.IsActive,
    };

    private static readonly GridQueryMap ListMap = new(new Dictionary<string, GridColumn>
    {
        ["code"] = new("b.code", GridColumnType.Text),
        ["name"] = new("b.name", GridColumnType.Text),
        ["city"] = new("b.city", GridColumnType.Text),
        ["stateCode"] = new("b.state_code", GridColumnType.Text),
        ["gstin"] = new("b.gstin", GridColumnType.Text),
        ["invoicePrefix"] = new("b.invoice_prefix", GridColumnType.Text),
        ["isDefault"] = new("b.is_default", GridColumnType.Boolean),
        ["isActive"] = new("b.is_active", GridColumnType.Boolean),
    }, defaultOrder: "b.name", tieBreaker: "b.id");

    public async Task<PagedResult<BranchListItem>> ListAsync(GridQueryRequest query, CancellationToken ct)
    {
        var grid = GridQuerySql.Build(query, ListMap, new DynamicParameters());
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QueryPageAsync<BranchListItem>("""
            b.id AS "Id", b.code AS "Code", b.name AS "Name", b.city AS "City", b.state_code AS "StateCode", b.gstin AS "Gstin",
            b.invoice_prefix AS "InvoicePrefix", b.is_default AS "IsDefault", b.is_active AS "IsActive"
            """, "core.branches b", null, grid, ct);
    }

    public async Task<Branch?> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await Db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<Branch>(new CommandDefinition(
            "SELECT * FROM core.branches WHERE id = @id", new { id }, cancellationToken: ct));
    }

    /// <summary>
    /// The branch row, locked until the save commits. A post holds it FOR SHARE (D18), so this waits for a running post
    /// and then sees its bill, and a post that comes later waits for this save and reads the new details: never a mix.
    /// </summary>
    public static Task<Branch?> LockAsync(long id, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.QuerySingleOrDefaultAsync<Branch>(new CommandDefinition(
            "SELECT * FROM core.branches WHERE id = @id FOR UPDATE", new { id }, scope.Transaction, cancellationToken: ct));

    public static Task<bool> CodeExistsAsync(string code, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM core.branches WHERE upper(code) = upper(@code))", new { code }, scope.Transaction, cancellationToken: ct));

    public static Task<bool> PrefixTakenAsync(string prefix, long exceptId, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM core.branches WHERE invoice_prefix = @prefix AND id <> @exceptId)",
            new { prefix, exceptId }, scope.Transaction, cancellationToken: ct));

    /// <summary>
    /// Whether a number of this branch's series was used in this financial year: a posted (or voided) bill, or an estimate
    /// (D19). Call it holding the row lock.
    /// </summary>
    public static Task<bool> HasNumbersInYearAsync(long id, short fiscalYear, ClientWriteScope scope, CancellationToken ct) =>
        scope.Connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM sales.invoice WHERE branch_id = @id AND status <> 'DRAFT' AND fiscal_year = @fiscalYear)
                OR EXISTS (SELECT 1 FROM sales.estimate WHERE branch_id = @id AND fiscal_year = @fiscalYear)
            """, new { id, fiscalYear }, scope.Transaction, cancellationToken: ct));

    /// <summary>What still lives at the branch: IN_STOCK tags, held drafts, and active users whose home branch it is (up to 5 named).</summary>
    public static async Task<BranchInUse> InUseAsync(long id, ClientWriteScope scope, CancellationToken ct)
    {
        var counts = await scope.Connection.QuerySingleAsync<(int Tags, int Drafts, int Users)>(new CommandDefinition("""
            SELECT (SELECT count(*)::int FROM inventory.tag WHERE branch_id = @id AND status = 'IN_STOCK'),
                   (SELECT count(*)::int FROM sales.invoice WHERE branch_id = @id AND status = 'DRAFT'),
                   (SELECT count(*)::int FROM core.users WHERE branch_id = @id AND is_active)
            """, new { id }, scope.Transaction, cancellationToken: ct));
        var users = counts.Users == 0 ? [] : (await scope.Connection.QueryAsync<string>(new CommandDefinition(
            "SELECT username FROM core.users WHERE branch_id = @id AND is_active ORDER BY username LIMIT 5",
            new { id }, scope.Transaction, cancellationToken: ct))).AsList();
        return new BranchInUse(counts.Tags, counts.Drafts, counts.Users, users);
    }
}

public sealed record BranchInUse(int InStockTags, int Drafts, int Users, IReadOnlyList<string> FirstUsers);
