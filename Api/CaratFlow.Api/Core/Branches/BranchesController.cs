using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Branches;

/// <summary>Branch master: paged list, get one, save one. No delete endpoint (D12). OWNER and ADMIN only.</summary>
[ApiController]
[Route("api/branches")]
public sealed class BranchesController(BranchService branches) : ControllerBase
{
    [HttpPost("list")]
    [RequirePermission(Permissions.BranchesManage)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<BranchListItem>>>> List([FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await branches.ListAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<BranchListItem>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.BranchesManage)]
    public async Task<ActionResult<ApiResponse<BranchDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<BranchDto>.Ok(await branches.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("save")]
    [RequirePermission(Permissions.BranchesManage)]
    public async Task<ActionResult<ApiResponse<MasterSaveResponse<long>>>> Save([FromBody] SaveObj<BranchSaveItem> changes, CancellationToken ct) =>
        Ok(ApiResponse<MasterSaveResponse<long>>.Ok(await branches.SaveAsync(changes, ct), HttpContext.TraceIdentifier));
}
