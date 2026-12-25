using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Inventory.Tags;

/// <summary>
/// Stock: the list with per-purity totals, one tag, save (add / edit), transfer and remove. There is no endpoint
/// that sells a tag: billing claims it through <see cref="TagStockService.ClaimAsync"/> inside the invoice.
/// Everything is limited to the signed-in branch (D2).
/// </summary>
[ApiController]
[Route("api/stock/tags")]
public sealed class TagsController(TagService tags, TagStockService stock) : ControllerBase
{
    [HttpPost("list")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<StockListResponse>>> List([FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var (result, meta) = await tags.ListAsync(query, ct);
        return Ok(ApiResponse<StockListResponse>.Ok(result, HttpContext.TraceIdentifier, pagination: meta));
    }

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<TagDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<TagDto>.Ok(await tags.GetAsync(id, null, ct), HttpContext.TraceIdentifier));

    /// <summary>By tag number (a scanned barcode), case-insensitive.</summary>
    [HttpGet("by-no/{tagNo}")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<TagDto>>> GetByNo(string tagNo, CancellationToken ct) =>
        // ASP.NET Core decodes a path except %2F. An imported old number may have a slash (D25).
        Ok(ApiResponse<TagDto>.Ok(await tags.GetAsync(null, tagNo.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase), ct), HttpContext.TraceIdentifier));

    [HttpPost("save")]
    [RequirePermission(Permissions.StockEdit)]
    public async Task<ActionResult<ApiResponse<TagSaveResponse>>> Save([FromBody] TagSaveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<TagSaveResponse>.Ok(await tags.SaveAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("{id:long}/transfer")]
    [RequirePermission(Permissions.StockMove)]
    public async Task<ActionResult<ApiResponse<TagMoveResponse>>> Transfer(long id, [FromBody] TagTransferRequest request, CancellationToken ct) =>
        Ok(ApiResponse<TagMoveResponse>.Ok(await stock.TransferAsync(id, request, ct), HttpContext.TraceIdentifier));

    [HttpPost("{id:long}/remove")]
    [RequirePermission(Permissions.StockMove)]
    public async Task<ActionResult<ApiResponse<TagMoveResponse>>> Remove(long id, [FromBody] TagRemoveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<TagMoveResponse>.Ok(await stock.RemoveAsync(id, request, ct), HttpContext.TraceIdentifier));
}
