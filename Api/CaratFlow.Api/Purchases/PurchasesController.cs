using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Purchases;

/// <summary>
/// Suppliers' bills of the signed-in branch, and what the shop owes a supplier (D27). Pieces are tagged through the tag screen's own
/// save, which names the line. A stored bill never changes: it can be cancelled while nothing of it is tagged.
/// </summary>
[ApiController]
[Route("api/purchases")]
public sealed class PurchasesController(PurchaseService service) : ControllerBase
{
    [HttpGet("setup")]
    [RequirePermission(Permissions.PurchaseEdit)]
    public async Task<ActionResult<ApiResponse<PurchaseSetup>>> Setup(CancellationToken ct) =>
        Ok(ApiResponse<PurchaseSetup>.Ok(await service.SetupAsync(ct), HttpContext.TraceIdentifier));

    /// <summary>Safe to send again with the same save key.</summary>
    [HttpPost]
    [RequirePermission(Permissions.PurchaseEdit)]
    public async Task<ActionResult<ApiResponse<PurchaseSaveAnswer>>> Save([FromBody] PurchaseSaveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PurchaseSaveAnswer>.Ok(await service.SaveAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("list")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<PurchaseList>>> List([FromBody] PurchaseListRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PurchaseList>.Ok(await service.ListAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<PurchaseDetail>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<PurchaseDetail>.Ok(await service.GetAsync(id, ct), HttpContext.TraceIdentifier));

    /// <summary>Only while no piece of it was tagged. The same reason again is no error.</summary>
    [HttpPost("{id:long}/cancel")]
    [RequirePermission(Permissions.PurchaseEdit)]
    public async Task<ActionResult<ApiResponse<PurchaseDetail>>> Cancel(long id, [FromBody] PurchaseReasonRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PurchaseDetail>.Ok(await service.CancelAsync(id, request, ct), HttpContext.TraceIdentifier));

    /// <summary>For the tag screen: what a piece takes from its line, and how many are left.</summary>
    [HttpGet("lines/{id:long}")]
    [RequirePermission(Permissions.PurchaseEdit)]
    public async Task<ActionResult<ApiResponse<PurchaseLineForTag>>> Line(long id, CancellationToken ct) =>
        Ok(ApiResponse<PurchaseLineForTag>.Ok(await service.LineAsync(id, ct), HttpContext.TraceIdentifier));

    /// <summary>The rest of a line will never be tagged, with a reason. The same reason again is no error.</summary>
    [HttpPost("lines/{id:long}/close")]
    [RequirePermission(Permissions.PurchaseEdit)]
    public async Task<ActionResult<ApiResponse<PurchaseDetail>>> Close(long id, [FromBody] PurchaseReasonRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PurchaseDetail>.Ok(await service.CloseLineAsync(id, request, ct), HttpContext.TraceIdentifier));

    [HttpGet("accounts/{supplierId:long}")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<SupplierAccount>>> Account(long supplierId, CancellationToken ct) =>
        Ok(ApiResponse<SupplierAccount>.Ok(await service.AccountAsync(supplierId, ct), HttpContext.TraceIdentifier));
}
