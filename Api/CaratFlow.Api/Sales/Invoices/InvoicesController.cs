using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Ledger;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Sales.Invoices;

/// <summary>
/// The billing counter: price a bill, hold it as a draft, reopen it, delete it, post it, print it, void it (D18).
/// Everything is limited to the signed-in branch (D2).
/// </summary>
[ApiController]
[Route("api/sales/invoices")]
public sealed class InvoicesController(
    InvoiceService invoices, InvoicePostService posting, InvoiceVoidService voiding, InvoicePrintService printing, InvoiceList list,
    MessageService messages) : ControllerBase
{
    /// <summary>Prices the bill and writes nothing. POST because the bill is a JSON body.</summary>
    [HttpPost("calculate")]
    [RequirePermission(Permissions.SalesBill)]
    public async Task<ActionResult<ApiResponse<InvoiceResponse>>> Calculate([FromBody] InvoiceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<InvoiceResponse>.Ok(await ToResponseAsync(await invoices.CalculateAsync(request, ct), ct), HttpContext.TraceIdentifier));

    [HttpPost("save")]
    [RequirePermission(Permissions.SalesBill)]
    public async Task<ActionResult<ApiResponse<InvoiceResponse>>> Save([FromBody] InvoiceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<InvoiceResponse>.Ok(await ToResponseAsync(await invoices.SaveAsync(request, ct), ct), HttpContext.TraceIdentifier));

    /// <summary>Posts the draft as saved: nothing but its version comes from the request. Safe to send again.</summary>
    [HttpPost("{id:long}/post")]
    [RequirePermission(Permissions.SalesBill)]
    public async Task<ActionResult<ApiResponse<PostInvoiceResponse>>> Post(long id, [FromBody] PostInvoiceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PostInvoiceResponse>.Ok(await posting.PostAsync(id, request.RowVersion, ct), HttpContext.TraceIdentifier));

    /// <summary>
    /// Voids a POSTED bill of this branch: refunds recorded, pieces back in stock, the number stays used (D18 "Void").
    /// Safe to send again: the same void by the same user answers <c>alreadyVoided</c>; any other earlier void is a 409.
    /// </summary>
    [HttpPost("{id:long}/void")]
    [RequirePermission(Permissions.SalesVoid)]
    public async Task<ActionResult<ApiResponse<VoidInvoiceResponse>>> Void(long id, [FromBody] VoidInvoiceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<VoidInvoiceResponse>.Ok(await voiding.VoidAsync(id, request, ct), HttpContext.TraceIdentifier));

    /// <summary>
    /// Opens the print of a POSTED or VOID bill: records the next copy number and answers it with the bill as stored.
    /// Not safe to send again: every call is one more copy ("print opened", D18 "Printing").
    /// </summary>
    [HttpPost("{id:long}/print")]
    [RequirePermission(Permissions.SalesBill)]
    public async Task<ActionResult<ApiResponse<InvoicePrintResponse>>> Print(long id, CancellationToken ct) =>
        Ok(ApiResponse<InvoicePrintResponse>.Ok(await printing.PrintAsync(id, ct), HttpContext.TraceIdentifier));

    /// <summary>The bill as stored. To price a reopened draft at the current rate, send it to calculate.</summary>
    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.SalesView)]
    public async Task<ActionResult<ApiResponse<InvoiceDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<InvoiceDto>.Ok(await invoices.GetAsync(id, ct), HttpContext.TraceIdentifier));

    /// <summary>How a bill's rest on udhaar stands now, for the void: what stays as the customer's credit. Null without one (D24).</summary>
    [HttpGet("{id:long}/on-account")]
    [RequirePermission(Permissions.UdhaarView)]
    public async Task<ActionResult<ApiResponse<BillOnAccount?>>> OnAccount(long id, CancellationToken ct) =>
        Ok(ApiResponse<BillOnAccount?>.Ok(await invoices.OnAccountAsync(id, ct), HttpContext.TraceIdentifier));

    /// <summary>
    /// Posted and void bills of this branch, newest first, and the cash-drawer strip of the chosen days (posted bills,
    /// payments received, refunds made, bills voided: see <see cref="InvoiceListSums"/>). The page's rows are in
    /// <c>data.rows</c>, the paging in the envelope.
    /// </summary>
    [HttpPost("list")]
    [RequirePermission(Permissions.SalesView)]
    public async Task<ActionResult<ApiResponse<InvoiceListResponse>>> List([FromBody] InvoiceListRequest request, CancellationToken ct)
    {
        var (response, meta) = await list.QueryAsync(request, ct);
        return Ok(ApiResponse<InvoiceListResponse>.Ok(response, HttpContext.TraceIdentifier, pagination: meta));
    }

    [HttpPost("drafts/list")]
    [RequirePermission(Permissions.SalesView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DraftListItem>>>> ListDrafts([FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await invoices.ListDraftsAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<DraftListItem>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [HttpDelete("{id:long}")]
    [RequirePermission(Permissions.SalesBill)]
    public async Task<ActionResult<ApiResponse<object?>>> Delete(long id, [FromQuery] int? rowVersion, CancellationToken ct)
    {
        await invoices.DeleteDraftAsync(id, rowVersion, ct);
        return Ok(ApiResponse<object?>.Ok(null, HttpContext.TraceIdentifier));
    }

    /// <summary>The legal problems' messages are errors (posting will refuse them); on a draft they are only warnings.</summary>
    private async Task<InvoiceResponse> ToResponseAsync(PricedInvoice priced, CancellationToken ct)
    {
        var lang = Request.Headers.AcceptLanguage.FirstOrDefault() ?? "en";
        var warnings = new List<ApiMessage>(priced.Problems.Count);
        foreach (var p in priced.Problems)
        {
            var message = await messages.GetAsync(p.MessageCode, lang, p.Field, p.Parameters, ct);
            warnings.Add(message with { Severity = "WARNING" });
        }
        return new InvoiceResponse(priced.Bill, priced.StateAssumed, warnings, priced.AlreadySaved);
    }
}
