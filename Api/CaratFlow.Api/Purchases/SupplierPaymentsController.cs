using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Purchases;

/// <summary>Payments to suppliers of the signed-in branch, and opening balances (D27 step 2). Every write is safe to send again with its key.</summary>
[ApiController]
[Route("api/purchases")]
public sealed class SupplierPaymentsController(SupplierPaymentService payments, SupplierOpeningService openings, SupplierDues dues, MoneyBackService moneyBack) : ControllerBase
{
    /// <summary>Money a supplier gives back out of the advance they hold (step 3).</summary>
    [HttpPost("money-back")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<MoneyBackResponse>>> MoneyBack([FromBody] MoneyBackRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MoneyBackResponse>.Ok(await moneyBack.SaveAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("money-back/{id:long}/correct")]
    [RequirePermission(Permissions.PurchaseReturn)]
    public async Task<ActionResult<ApiResponse<MoneyBackResponse>>> CorrectMoneyBack(long id, [FromBody] SupplierCorrectRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MoneyBackResponse>.Ok(await moneyBack.CorrectAsync(id, request, ct), HttpContext.TraceIdentifier));

    [HttpGet("money-back/{id:long}")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<MoneyBackDto>>> GetMoneyBack(long id, CancellationToken ct) =>
        Ok(ApiResponse<MoneyBackDto>.Ok(await moneyBack.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("payments")]
    [RequirePermission(Permissions.PurchasePay)]
    public async Task<ActionResult<ApiResponse<SupplierPaymentResponse>>> Pay([FromBody] SupplierPaymentRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierPaymentResponse>.Ok(await payments.PayAsync(request, ct), HttpContext.TraceIdentifier));

    [HttpPost("payments/{id:long}/correct")]
    [RequirePermission(Permissions.PurchasePay)]
    public async Task<ActionResult<ApiResponse<SupplierPaymentResponse>>> Correct(long id, [FromBody] SupplierCorrectRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierPaymentResponse>.Ok(await payments.CorrectAsync(id, request, ct), HttpContext.TraceIdentifier));

    /// <summary>Opens the voucher's print. Not safe to send again: every call is one more copy, as a receipt's (D24).</summary>
    [HttpPost("payments/{id:long}/print")]
    [RequirePermission(Permissions.PurchasePay)]
    public async Task<ActionResult<ApiResponse<SupplierPaymentPrint>>> Print(long id, CancellationToken ct) =>
        Ok(ApiResponse<SupplierPaymentPrint>.Ok(await payments.PrintAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpGet("payments/{id:long}")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<SupplierPaymentDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<SupplierPaymentDto>.Ok(await payments.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("payments/list")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<SupplierPaymentList>>> List([FromBody] SupplierPaymentListRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierPaymentList>.Ok(await payments.ListAsync(request, ct), HttpContext.TraceIdentifier));

    /// <summary>What must be paid and when; or the suppliers holding an advance of ours.</summary>
    [HttpPost("due")]
    [RequirePermission(Permissions.PurchaseView)]
    public async Task<ActionResult<ApiResponse<SupplierDueResponse>>> Due([FromBody] SupplierDueRequest request, CancellationToken ct)
    {
        var (response, meta) = await dues.QueryAsync(request, ct);
        return Ok(ApiResponse<SupplierDueResponse>.Ok(response, HttpContext.TraceIdentifier, pagination: meta));
    }

    [HttpPost("accounts/{supplierId:long}/opening")]
    [RequirePermission(Permissions.PurchaseOpening)]
    public async Task<ActionResult<ApiResponse<SupplierAccount>>> Opening(long supplierId, [FromBody] SupplierOpeningRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierAccount>.Ok(await openings.SaveAsync(supplierId, request, ct), HttpContext.TraceIdentifier));

    [HttpPost("accounts/{supplierId:long}/opening/correct")]
    [RequirePermission(Permissions.PurchaseOpening)]
    public async Task<ActionResult<ApiResponse<SupplierAccount>>> CorrectOpening(long supplierId, [FromBody] SupplierCorrectRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SupplierAccount>.Ok(await openings.CorrectAsync(supplierId, request, ct), HttpContext.TraceIdentifier));
}
