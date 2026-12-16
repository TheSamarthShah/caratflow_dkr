using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Auth.Access;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Parties;

/// <summary>Party master: paged list (GridQuery), get one, save one. No delete endpoint (D12).</summary>
[ApiController]
[Route("api/parties")]
public sealed class PartiesController(PartyService parties) : ControllerBase
{
    /// <summary>POST, not GET: the grid's query (sort, filters, page) is a JSON object.</summary>
    [RequirePermission(Permissions.PartiesView)]
    [HttpPost("list")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PartyListItem>>>> List(
        [FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await parties.ListAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<PartyListItem>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [RequirePermission(Permissions.PartiesView)]
    [HttpGet("{id:long}")]
    public async Task<ActionResult<ApiResponse<PartyDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<PartyDto>.Ok(await parties.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [RequirePermission(Permissions.PartiesEdit)]
    [HttpPost("save")]
    public async Task<ActionResult<ApiResponse<MasterSaveResponse<long>>>> Save(
        [FromBody] SaveObj<PartySaveItem> changes, CancellationToken ct) =>
        Ok(ApiResponse<MasterSaveResponse<long>>.Ok(await parties.SaveAsync(changes, ct), HttpContext.TraceIdentifier));
}
