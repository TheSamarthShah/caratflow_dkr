using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.OldGold;

/// <summary>
/// The old gold book (D22) of the signed-in branch: packets waiting for a second weighing, the weighing itself, and the book.
/// Packets are never created here: the database makes them when a bill is posted.
/// </summary>
[ApiController]
[Route("api/old-gold")]
public sealed class OldGoldController(OldGoldService service) : ControllerBase
{
    /// <summary>Packets at the counter or missing, without any figure of the bill.</summary>
    [HttpGet("waiting")]
    [RequirePermission(Permissions.OldGoldCheck)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<OldGoldWaiting>>>> Waiting(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<OldGoldWaiting>>.Ok(await service.WaitingAsync(ct), HttpContext.TraceIdentifier));

    /// <summary>Safe to send again with the same check key.</summary>
    [HttpPost("checks")]
    [RequirePermission(Permissions.OldGoldCheck)]
    public async Task<ActionResult<ApiResponse<OldGoldCheckResult>>> Check([FromBody] OldGoldCheckRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OldGoldCheckResult>.Ok(await service.CheckAsync(request, ct), HttpContext.TraceIdentifier));

    /// <summary>Why a weighing differs. Once per weighing; the same reason again is no error.</summary>
    [HttpPost("checks/{id:long}/reason")]
    [RequirePermission(Permissions.OldGoldCheck)]
    public async Task<ActionResult<ApiResponse<OldGoldCheckDto>>> Reason(long id, [FromBody] OldGoldReasonRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OldGoldCheckDto>.Ok(await service.AddReasonAsync(id, request, ct), HttpContext.TraceIdentifier));

    [HttpPost("list")]
    [RequirePermission(Permissions.OldGoldView)]
    public async Task<ActionResult<ApiResponse<OldGoldList>>> List([FromBody] OldGoldListRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OldGoldList>.Ok(await service.ListAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.OldGoldView)]
    public async Task<ActionResult<ApiResponse<OldGoldDetail>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<OldGoldDetail>.Ok(await service.GetAsync(id, ct), HttpContext.TraceIdentifier));
}
