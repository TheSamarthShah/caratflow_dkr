using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Parties;

/// <summary>Party master: paged list (GridQuery), get one, save one. No delete endpoint (D12).</summary>
[ApiController]
[Route("api/parties")]
public sealed class PartiesController(PartyService parties) : ControllerBase
{
    /// <summary>POST, not GET: the grid's query (sort, filters, page) is a JSON object.</summary>
    [HttpPost("list")]
    [RequirePermission(Permissions.PartiesView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PartyListItem>>>> List(
        [FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await parties.ListAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<PartyListItem>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.PartiesView)]
    public async Task<ActionResult<ApiResponse<PartyDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<PartyDto>.Ok(await parties.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("save")]
    [RequirePermission(Permissions.PartiesEdit)] // limits and is_active need more (checked in PartyService)
    public async Task<ActionResult<ApiResponse<MasterSaveResponse<long>>>> Save(
        [FromBody] SaveObj<PartySaveItem> changes, CancellationToken ct) =>
        Ok(ApiResponse<MasterSaveResponse<long>>.Ok(await parties.SaveAsync(changes, ct), HttpContext.TraceIdentifier));
}
