using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Sales.Estimates;

/// <summary>
/// Estimates (D19): save one, find it, print it, start a bill from it. No update and no delete. Everything is limited to
/// the signed-in branch (D2).
/// </summary>
[ApiController]
[Route("api/sales/estimates")]
public sealed class EstimatesController(EstimateService estimates, EstimateList list) : ControllerBase
{
    /// <summary>Safe to send again with the same save key: a repeat answers the same estimate (<c>alreadySaved</c>).</summary>
    [HttpPost("save")]
    [RequirePermission(Permissions.SalesBill)]
    public async Task<ActionResult<ApiResponse<EstimateSaveResponse>>> Save([FromBody] EstimateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<EstimateSaveResponse>.Ok(await estimates.SaveAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.SalesView)]
    public async Task<ActionResult<ApiResponse<EstimateDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<EstimateDto>.Ok(await estimates.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("list")]
    [RequirePermission(Permissions.SalesView)]
    public async Task<ActionResult<ApiResponse<EstimateListResponse>>> List([FromBody] EstimateListRequest request, CancellationToken ct)
    {
        var (response, meta) = await list.QueryAsync(request, ct);
        return Ok(ApiResponse<EstimateListResponse>.Ok(response, HttpContext.TraceIdentifier, pagination: meta));
    }

    /// <summary>For the print page. Writes nothing: an estimate has no "original", so its copies are not counted.</summary>
    [HttpGet("{id:long}/print")]
    [RequirePermission(Permissions.SalesBill)]
    public async Task<ActionResult<ApiResponse<EstimatePrintResponse>>> Print(long id, CancellationToken ct) =>
        Ok(ApiResponse<EstimatePrintResponse>.Ok(await estimates.PrintAsync(id, ct), HttpContext.TraceIdentifier));

    /// <summary>What a new bill made from this estimate starts with. Writes nothing and reserves nothing.</summary>
    [HttpGet("{id:long}/for-bill")]
    [RequirePermission(Permissions.SalesBill)]
    public async Task<ActionResult<ApiResponse<EstimateForBill>>> ForBill(long id, CancellationToken ct) =>
        Ok(ApiResponse<EstimateForBill>.Ok(await estimates.ForBillAsync(id, ct), HttpContext.TraceIdentifier));
}
