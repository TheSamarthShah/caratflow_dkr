using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Audit;

/// <summary>Change history (D15). Read-only: the history is written by a database trigger, never by the API.</summary>
[ApiController]
[Route("api/audit")]
public sealed class AuditController(ChangeHistoryService history) : ControllerBase
{
    /// <summary>Change history report: filter by table, record, user and Indian calendar days.</summary>
    [HttpPost("history")]
    [RequirePermission(Permissions.AuditView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ChangeHistoryRow>>>> History(
        [FromBody] ChangeHistoryRequest request, CancellationToken ct)
    {
        var (rows, meta) = await history.QueryAsync(request, ct);
        return Ok(ApiResponse<IReadOnlyList<ChangeHistoryRow>>.Ok(rows, HttpContext.TraceIdentifier, pagination: meta));
    }
}
