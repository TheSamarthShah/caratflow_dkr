using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Purchases;

/// <summary>Goods returned to suppliers by the signed-in branch (D27 step 3). Every write is safe to send again with its key.</summary>
[ApiController]
[Route("api/purchases/returns")]
public sealed class SupplierReturnsController(SupplierReturnService returns, CreditNoteService notes) : ControllerBase
{
    /// <summary>Returns that wait for the supplier's credit note, oldest first; or all of some days.</summary>
    [HttpPost("list")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<ReturnList>>> List([FromBody] ReturnListRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReturnList>.Ok(await notes.ListAsync(request, ct), HttpContext.TraceIdentifier));

    /// <summary>The supplier's credit note, or the written confirmation of one without a GSTIN. The same again is no error.</summary>
    [HttpPost("{id:long}/credit-note")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<SupplierReturnDto>>> CreditNote(long id, [FromBody] CreditNoteRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierReturnDto>.Ok(await notes.EnterAsync(id, request, ct), HttpContext.TraceIdentifier));

    [HttpPost("{id:long}/credit-note/withdraw")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<SupplierReturnDto>>> WithdrawNote(long id, [FromBody] CreditNoteWithdrawRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierReturnDto>.Ok(await notes.WithdrawAsync(id, request, ct), HttpContext.TraceIdentifier));

    /// <summary>A scanned tag: the piece, or why it can't go back.</summary>
    [HttpPost("tag")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<ReturnPiece>>> Tag([FromBody] ReturnTagRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReturnPiece>.Ok(await returns.TagAsync(request, ct), HttpContext.TraceIdentifier));

    /// <summary>The supplier with the bill lines that still have pieces without a tag.</summary>
    [HttpGet("supplier/{supplierId:long}")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<ReturnSupplier>>> Supplier(long supplierId, CancellationToken ct) =>
        Ok(ApiResponse<ReturnSupplier>.Ok(await returns.SupplierAsync(supplierId, ct), HttpContext.TraceIdentifier));

    /// <summary>Shares, weights and problems of the lines typed so far. Stores nothing.</summary>
    [HttpPost("preview")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<ReturnPreview>>> Preview([FromBody] ReturnPreviewRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReturnPreview>.Ok(await returns.PreviewAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<SupplierReturnResponse>>> Save([FromBody] SupplierReturnRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierReturnResponse>.Ok(await returns.SaveAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("{id:long}/take-back")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<SupplierReturnResponse>>> TakeBack(long id, [FromBody] SupplierCorrectRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierReturnResponse>.Ok(await returns.TakeBackAsync(id, request, ct), HttpContext.TraceIdentifier));

    /// <summary>Opens the paper's print. Not safe to send again: every call is one more copy, as a voucher's.</summary>
    [HttpPost("{id:long}/print")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<SupplierReturnPrint>>> Print(long id, CancellationToken ct) =>
        Ok(ApiResponse<SupplierReturnPrint>.Ok(await returns.PrintAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<SupplierReturnDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<SupplierReturnDto>.Ok(await returns.GetAsync(id, ct), HttpContext.TraceIdentifier));
}
