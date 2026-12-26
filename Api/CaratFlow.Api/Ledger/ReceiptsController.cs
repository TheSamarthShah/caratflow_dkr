using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Ledger;

/// <summary>Receipts of the signed-in branch (D24). All three writes are safe to send again with the same key.</summary>
[ApiController]
[Route("api/receipts")]
public sealed class ReceiptsController(ReceiptService receipts) : ControllerBase
{
    [HttpPost]
    [RequirePermission(Permissions.UdhaarReceive)]
    public async Task<ActionResult<ApiResponse<ReceiptResponse>>> Receive([FromBody] ReceiptRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReceiptResponse>.Ok(await receipts.ReceiveAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("pay-back")]
    [RequirePermission(Permissions.UdhaarCorrect)]
    public async Task<ActionResult<ApiResponse<ReceiptResponse>>> PayBack([FromBody] PayBackRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReceiptResponse>.Ok(await receipts.PayBackAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("{id:long}/correct")]
    [RequirePermission(Permissions.UdhaarCorrect)]
    public async Task<ActionResult<ApiResponse<ReceiptResponse>>> Correct(long id, [FromBody] CorrectReceiptRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReceiptResponse>.Ok(await receipts.CorrectAsync(id, request, ct), HttpContext.TraceIdentifier));

    /// <summary>
    /// Opens the print: counts the next copy and answers it with the receipt as stored. Not safe to send again: every call is
    /// one more copy ("print opened", as a bill's, D18 "Printing"). For who may take money, as the bill's is for who may bill.
    /// </summary>
    [HttpPost("{id:long}/print")]
    [RequirePermission(Permissions.UdhaarReceive)]
    public async Task<ActionResult<ApiResponse<ReceiptPrintResponse>>> Print(long id, CancellationToken ct) =>
        Ok(ApiResponse<ReceiptPrintResponse>.Ok(await receipts.PrintAsync(id, ct), HttpContext.TraceIdentifier));

    /// <summary>For the screen: the same today and in a year.</summary>
    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.UdhaarView)]
    public async Task<ActionResult<ApiResponse<ReceiptDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<ReceiptDto>.Ok(await receipts.GetAsync(id, ct), HttpContext.TraceIdentifier));
}
