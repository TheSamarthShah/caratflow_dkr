using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using Dapper;

namespace CaratFlow.Api.Core.Audit;

/// <summary>
/// Reads audit.row_change (D15). Read-only: rows are written only by the database trigger
/// <c>audit.record_row_change</c>, never by the API.
/// <para>
/// Not limited to the signed-in branch: the tables with history are client-wide masters (users sign in to any
/// branch), so the branch is a column and a filter here, not an isolation rule.
/// </para>
/// </summary>
[Scoped]
public sealed class ChangeHistoryRepository(IClientDb db)
{
    /// <summary>Report whitelist: UI field → SQL. Old and new values are free text, shown but not sortable.</summary>
    public static readonly GridQueryMap Map = new(new Dictionary<string, GridColumn>
    {
        ["changedAt"] = new("c.changed_at", GridColumnType.TimestampAsIstDate),
        ["userId"] = new("c.user_id", GridColumnType.Text),
        ["userName"] = new("u.full_name", GridColumnType.Text),
        ["branchName"] = new("b.name", GridColumnType.Text),
        ["tableName"] = new("c.table_name", GridColumnType.Text),
        ["rowKey"] = new("c.row_key", GridColumnType.Text),
        ["action"] = new("d.action", GridColumnType.Text),
        ["columnName"] = new("d.col", GridColumnType.Text),
        ["oldValue"] = new("(d.old_value #>> '{}')", GridColumnType.Text, Sortable: false),
        ["newValue"] = new("(d.new_value #>> '{}')", GridColumnType.Text, Sortable: false),
        ["dbRole"] = new("c.db_role", GridColumnType.Text),
    }, defaultOrder: "c.changed_at DESC", tieBreaker: "c.id DESC, d.col NULLS FIRST");

    /// <summary>
    /// One change becomes its report lines: INSERT / DELETE one line, UPDATE one line per changed column.
    /// A hidden column carries {"changed": true} instead of values, so it has no old or new value.
    /// </summary>
    private const string From = $"""
        audit.row_change c
        CROSS JOIN LATERAL (
            SELECT NULL::text AS col, NULL::jsonb AS old_value, NULL::jsonb AS new_value,
                   CASE c.operation WHEN 'INSERT' THEN '{ChangeHistoryActions.Created}' ELSE '{ChangeHistoryActions.Deleted}' END AS action
            WHERE c.operation <> 'UPDATE'
            UNION ALL
            SELECT e.key, e.value -> 'old', e.value -> 'new',
                   CASE
                       WHEN c.table_name = 'core.users' AND e.key = 'tokens_valid_after' THEN '{ChangeHistoryActions.Password}'
                       WHEN e.value ? 'changed' THEN '{ChangeHistoryActions.HiddenChanged}'
                       ELSE '{ChangeHistoryActions.Changed}'
                   END
            FROM jsonb_each(c.changes) e
            WHERE c.operation = 'UPDATE'
        ) d
        LEFT JOIN core.users u ON u.id = c.user_id
        LEFT JOIN core.branches b ON b.id = c.branch_id
        """;

    // Column order = ChangeHistoryRow's constructor (Dapper maps a positional record by its constructor).
    private const string Select = """
        c.id::text || ':' || COALESCE(d.col, '') AS "LineId", c.id AS "ChangeId", c.changed_at AS "ChangedAt",
        c.user_id AS "UserId", u.full_name AS "UserName", b.name AS "BranchName", c.table_name AS "TableName",
        c.row_key AS "RowKey", d.action AS "Action", d.col AS "ColumnName",
        (d.old_value #>> '{}') AS "OldValue", (d.new_value #>> '{}') AS "NewValue", c.db_role AS "DbRole",
        c.tx_id AS "TxId"
        """;

    /// <summary>
    /// History between two Indian calendar days (inclusive). The days become a UTC instant range in SQL, so the
    /// index on changed_at is used and a change at 00:30 IST lands on the right day.
    /// </summary>
    public async Task<PagedResult<ChangeHistoryRow>> QueryAsync(
        string? tableName, string? rowKey, string? userId, DateOnly from, DateOnly to, GridQueryRequest query, CancellationToken ct)
    {
        var p = new DynamicParameters();
        p.Add("h_from", from);
        p.Add("h_to", to);
        p.Add("h_table", tableName);
        p.Add("h_key", rowKey);
        p.Add("h_user", userId);
        var grid = GridQuerySql.Build(query, Map, p);

        var where = $"""
            c.changed_at >= (@h_from::date::timestamp AT TIME ZONE '{GridQuerySql.BusinessTimeZone}')
            AND c.changed_at < ((@h_to::date + 1)::timestamp AT TIME ZONE '{GridQuerySql.BusinessTimeZone}')
            AND (@h_table::text IS NULL OR c.table_name = @h_table)
            AND (@h_key::text IS NULL OR c.row_key = @h_key)
            AND (@h_user::text IS NULL OR c.user_id = @h_user)
            """;

        await using var conn = await db.OpenAsync(ct);
        return await conn.QueryPageAsync<ChangeHistoryRow>(Select, From, where, grid, ct);
    }
}
