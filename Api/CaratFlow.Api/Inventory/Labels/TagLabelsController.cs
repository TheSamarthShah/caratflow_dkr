using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Inventory.Labels;

/// <summary>
/// Labels for the pieces of the signed-in branch (D26). Who may add a tag may print its label. How often a label was printed is
/// read on the tag (<c>TagDto.Labels</c>) and in a stock count's result, with <c>stock.countView</c>.
/// </summary>
[ApiController]
[Route("api/stock/labels")]
[RequirePermission(Permissions.StockEdit)]
public sealed class TagLabelsController(TagLabelService labels, TagLabelSettingsService settings) : ControllerBase
{
    /// <summary>How many labels a print of the filtered stock list would be.</summary>
    [HttpPost("check")]
    public async Task<ActionResult<ApiResponse<TagLabelCheck>>> Check([FromBody] TagLabelCheckRequest request, CancellationToken ct) =>
        Ok(ApiResponse<TagLabelCheck>.Ok(await labels.CheckAsync(request, ct), HttpContext.TraceIdentifier));

    /// <summary>Counts the labels and answers what stands on them. Not safe to send again: every answer counts.</summary>
    [HttpPost("print")]
    public async Task<ActionResult<ApiResponse<TagLabelPrintResponse>>> Print([FromBody] TagLabelPrintRequest request, CancellationToken ct) =>
        Ok(ApiResponse<TagLabelPrintResponse>.Ok(await labels.PrintAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpGet("settings")]
    public async Task<ActionResult<ApiResponse<TagLabelSettingsDto>>> Settings(CancellationToken ct) =>
        Ok(ApiResponse<TagLabelSettingsDto>.Ok(await settings.GetAsync(ct), HttpContext.TraceIdentifier));

    [HttpPost("settings")]
    public async Task<ActionResult<ApiResponse<TagLabelSettingsDto>>> Save([FromBody] TagLabelSettingsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<TagLabelSettingsDto>.Ok(await settings.SaveAsync(request, ct), HttpContext.TraceIdentifier));
}
