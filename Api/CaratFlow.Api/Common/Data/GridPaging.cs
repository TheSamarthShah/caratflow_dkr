using CaratFlow.Api.Common.Models;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Common.Data;

public sealed record PagedResult<T>(IReadOnlyList<T> Rows, long Total, int PageIndex, int PageSize)
{
    /// <summary>The envelope's pagination block (1-based page, as ApiResponse documents it).</summary>
    public PaginationMeta Meta => new(PageIndex + 1, PageSize, Total, (int)Math.Ceiling(Total / (double)PageSize));
}

public static class GridPaging
{
    /// <summary>
    /// Runs one page of a list: a COUNT over the same WHERE, then the rows. Every SQL piece passed here is
    /// server-owned (the select list, FROM with joins, the base filter); the client's part arrives already
    /// translated and parameterized in <paramref name="grid"/>.
    /// </summary>
    /// <param name="baseWhere">The slice's own rule, e.g. branch isolation. Always ANDed, so a client
    /// filter with <c>match: "any"</c> can never widen it.</param>
    public static async Task<PagedResult<T>> QueryPageAsync<T>(
        this NpgsqlConnection conn,
        string select,
        string from,
        string? baseWhere,
        GridSql grid,
        CancellationToken ct = default)
    {
        var where = baseWhere is null ? grid.Where : $"({baseWhere}) AND {grid.Where}";
        grid.Parameters.Add("gq_limit", grid.Limit);
        grid.Parameters.Add("gq_offset", grid.Offset);

        var total = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            $"SELECT count(*) FROM {from} WHERE {where}", grid.Parameters, cancellationToken: ct));
        var rows = await conn.QueryAsync<T>(new CommandDefinition(
            $"SELECT {select} FROM {from} WHERE {where} ORDER BY {grid.OrderBy} LIMIT @gq_limit OFFSET @gq_offset",
            grid.Parameters, cancellationToken: ct));

        return new PagedResult<T>(rows.AsList(), total, grid.Offset / grid.Limit, grid.Limit);
    }
}
