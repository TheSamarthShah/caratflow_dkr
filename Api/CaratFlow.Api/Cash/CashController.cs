using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Cash;

/// <summary>
/// Day close (D21) of the signed-in branch: cash entries, blind counts, the closing, the list of days. Nothing here changes a
/// stored row; every answer that carries an expected amount is the answer to a count or is read with <c>cash.view</c>,
/// except a later reading of the day being counted by someone who may count it (they saw it, or can count again).
/// </summary>
[ApiController]
[Route("api/cash")]
public sealed class CashController(CashService cash, CashQueries queries) : ControllerBase
{
    /// <summary>The closing screen's start. Before the first count of the day: no expected amount, no cash sum.</summary>
    [HttpGet("day")]
    [RequirePermission(Permissions.CashCount)]
    public async Task<ActionResult<ApiResponse<CashDayState>>> Day([FromQuery] DateOnly? day, CancellationToken ct) =>
        Ok(ApiResponse<CashDayState>.Ok(await queries.DayStateAsync(day, ct), HttpContext.TraceIdentifier));

    /// <summary>Safe to send again with the same count key.</summary>
    [HttpPost("counts")]
    [RequirePermission(Permissions.CashCount)]
    public async Task<ActionResult<ApiResponse<CashCountResult>>> Count([FromBody] CashCountRequest request, CancellationToken ct) =>
        Ok(ApiResponse<CashCountResult>.Ok(await cash.CountAsync(request, ct), HttpContext.TraceIdentifier));

    /// <summary>Safe to send again with the same close key. Money taken out needs <c>cash.takeOut</c> (checked inside).</summary>
    [HttpPost("closings")]
    [RequirePermission(Permissions.CashCount)]
    public async Task<ActionResult<ApiResponse<CashCloseResult>>> Close([FromBody] CashCloseRequest request, CancellationToken ct) =>
        Ok(ApiResponse<CashCloseResult>.Ok(await cash.CloseAsync(request, ct), HttpContext.TraceIdentifier));

    /// <summary>A new entry or a correction. Bank and owner entries need <c>cash.takeOut</c> (checked inside).</summary>
    [HttpPost("movements")]
    [RequirePermission(Permissions.CashCount)]
    public async Task<ActionResult<ApiResponse<CashMovementResponse>>> AddMovement([FromBody] CashMovementRequest request, CancellationToken ct) =>
        Ok(ApiResponse<CashMovementResponse>.Ok(await cash.AddMovementAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("movements/list")]
    [RequirePermission(Permissions.CashCount)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<CashMovementDto>>>> Movements([FromBody] CashMovementListRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<CashMovementDto>>.Ok(await queries.MovementListAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("days/list")]
    [RequirePermission(Permissions.CashView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<CashDayRow>>>> Days([FromBody] CashDayListRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<CashDayRow>>.Ok(await queries.DayListAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpGet("days/{day}")]
    [RequirePermission(Permissions.CashView)]
    public async Task<ActionResult<ApiResponse<CashDayReport>>> DayReport(DateOnly day, CancellationToken ct) =>
        Ok(ApiResponse<CashDayReport>.Ok(await queries.DayReportAsync(day, ct), HttpContext.TraceIdentifier));
}
