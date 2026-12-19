using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Purities;

/// <summary>Purity master: paged list, get one, save one. No delete (D12).</summary>
[ApiController]
[Route("api/purities")]
public sealed class PuritiesController(PurityService purities) : ControllerBase
{
    [HttpPost("list")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PurityDto>>>> List([FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await purities.ListAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<PurityDto>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<PurityDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<PurityDto>.Ok(await purities.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("save")]
    [RequirePermission(Permissions.PuritiesEdit)]
    public async Task<ActionResult<ApiResponse<MasterSaveResponse<long>>>> Save(
        [FromBody] SaveObj<PuritySaveItem> changes, CancellationToken ct) =>
        Ok(ApiResponse<MasterSaveResponse<long>>.Ok(await purities.SaveAsync(changes, ct), HttpContext.TraceIdentifier));
}
