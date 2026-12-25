using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Summary;

/// <summary>The owner's evening summary (D23) of the signed-in branch. Nothing here writes a summary: only the worker does.</summary>
[ApiController]
[Route("api/summary")]
public sealed class SummaryController(SummaryService summaries) : ControllerBase
{
    /// <param name="day">Blank: the last day that has a summary.</param>
    [HttpGet("day")]
    [RequirePermission(Permissions.SummaryView)]
    public async Task<ActionResult<ApiResponse<SummaryDayDto>>> Day([FromQuery] DateOnly? day, CancellationToken ct) =>
        Ok(ApiResponse<SummaryDayDto>.Ok(await summaries.DayAsync(day, ct), HttpContext.TraceIdentifier));

    [HttpGet("settings")]
    [RequirePermission(Permissions.SummarySettings)]
    public async Task<ActionResult<ApiResponse<SummarySettingsDto>>> Settings(CancellationToken ct) =>
        Ok(ApiResponse<SummarySettingsDto>.Ok(await summaries.SettingsAsync(ct), HttpContext.TraceIdentifier));

    /// <summary>The phone number travels in the body only: addresses are logged, bodies are not.</summary>
    [HttpPost("settings")]
    [RequirePermission(Permissions.SummarySettings)]
    public async Task<ActionResult<ApiResponse<SummarySettingsDto>>> Save([FromBody] SummarySettingsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SummarySettingsDto>.Ok(await summaries.SaveAsync(request, ct), HttpContext.TraceIdentifier));
}
