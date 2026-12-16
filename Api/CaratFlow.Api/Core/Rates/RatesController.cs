using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Auth.Access;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Rates;

/// <summary>Daily rates: paged list, get one, add one, history report. No update or delete (D12).</summary>
[ApiController]
[Route("api/rates")]
public sealed class RatesController(RateService rates) : ControllerBase
{
    [RequirePermission(Permissions.RatesView)]
    [HttpPost("list")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<RateListItem>>>> List(
        [FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await rates.ListAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<RateListItem>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [RequirePermission(Permissions.RatesView)]
    [HttpGet("{id:long}")]
    public async Task<ActionResult<ApiResponse<RateDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<RateDto>.Ok(await rates.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [RequirePermission(Permissions.RatesAdd)]
    [HttpPost("save")]
    public async Task<ActionResult<ApiResponse<MasterSaveResponse<long>>>> Save(
        [FromBody] SaveObj<RateSaveItem> changes, CancellationToken ct) =>
        Ok(ApiResponse<MasterSaveResponse<long>>.Ok(await rates.SaveAsync(changes, ct), HttpContext.TraceIdentifier));

    /// <summary>Rate history report: one purity, a range of Indian calendar days; footer averages over all rows.</summary>
    [RequirePermission(Permissions.RatesView)]
    [HttpPost("history")]
    public async Task<ActionResult<ApiResponse<RateHistoryResponse>>> History(
        [FromBody] RateHistoryRequest request, CancellationToken ct)
    {
        var (result, meta) = await rates.HistoryAsync(request, ct);
        return Ok(ApiResponse<RateHistoryResponse>.Ok(result, HttpContext.TraceIdentifier, pagination: meta));
    }
}
