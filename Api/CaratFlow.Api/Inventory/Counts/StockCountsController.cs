using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Inventory.Counts;

/// <summary>
/// Stock counts (D20) of the signed-in branch: start one, scan into it, close or cancel it, read the result. No endpoint
/// changes stock, and none changes an ended count.
/// </summary>
[ApiController]
[Route("api/stock/counts")]
public sealed class StockCountsController(StockCountService counts, StockCountQueries queries) : ControllerBase
{
    /// <summary>The open count for the scanning screen. A cashier's only way to it: they can't see the list.</summary>
    [HttpGet("open")]
    [RequirePermission(Permissions.StockCount)]
    public async Task<ActionResult<ApiResponse<OpenStockCountResponse>>> Open(CancellationToken ct) =>
        Ok(ApiResponse<OpenStockCountResponse>.Ok(new OpenStockCountResponse(await queries.OpenAsync(ct)), HttpContext.TraceIdentifier));

    /// <summary>Safe to send again with the same scan key.</summary>
    [HttpPost("{id:long}/scans")]
    [RequirePermission(Permissions.StockCount)]
    public async Task<ActionResult<ApiResponse<StockCountScanAnswer>>> Scan(long id, [FromBody] StockCountScanRequest request, CancellationToken ct) =>
        Ok(ApiResponse<StockCountScanAnswer>.Ok(await counts.ScanAsync(id, request, ct), HttpContext.TraceIdentifier));

    [HttpPost("start")]
    [RequirePermission(Permissions.StockCountManage)]
    public async Task<ActionResult<ApiResponse<StockCountDto>>> Start([FromBody] StockCountStartRequest request, CancellationToken ct)
    {
        var id = await counts.StartAsync(request, ct);
        return Ok(ApiResponse<StockCountDto>.Ok(await queries.GetAsync(id, ct), HttpContext.TraceIdentifier));
    }

    /// <summary>Safe to send again: a closed count answers its stored result (<c>alreadyEnded</c>).</summary>
    [HttpPost("{id:long}/close")]
    [RequirePermission(Permissions.StockCountManage)]
    public async Task<ActionResult<ApiResponse<StockCountEndResponse>>> Close(long id, CancellationToken ct)
    {
        var already = await counts.CloseAsync(id, ct);
        return Ok(ApiResponse<StockCountEndResponse>.Ok(new StockCountEndResponse(await queries.GetAsync(id, ct), already), HttpContext.TraceIdentifier));
    }

    [HttpPost("{id:long}/cancel")]
    [RequirePermission(Permissions.StockCountManage)]
    public async Task<ActionResult<ApiResponse<StockCountEndResponse>>> Cancel(long id, [FromBody] StockCountCancelRequest request, CancellationToken ct)
    {
        var already = await counts.CancelAsync(id, request, ct);
        return Ok(ApiResponse<StockCountEndResponse>.Ok(new StockCountEndResponse(await queries.GetAsync(id, ct), already), HttpContext.TraceIdentifier));
    }

    [HttpPost("list")]
    [RequirePermission(Permissions.StockCountView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StockCountListItem>>>> List([FromBody] StockCountListRequest request, CancellationToken ct)
    {
        var (rows, meta) = await queries.ListAsync(request, ct);
        return Ok(ApiResponse<IReadOnlyList<StockCountListItem>>.Ok(rows, HttpContext.TraceIdentifier, pagination: meta));
    }

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.StockCountView)]
    public async Task<ActionResult<ApiResponse<StockCountDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<StockCountDto>.Ok(await queries.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("{id:long}/pieces")]
    [RequirePermission(Permissions.StockCountView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StockCountPieceDto>>>> Pieces(long id, [FromBody] StockCountPiecesRequest request, CancellationToken ct)
    {
        var (rows, meta) = await queries.PiecesAsync(id, request, ct);
        return Ok(ApiResponse<IReadOnlyList<StockCountPieceDto>>.Ok(rows, HttpContext.TraceIdentifier, pagination: meta));
    }
}
