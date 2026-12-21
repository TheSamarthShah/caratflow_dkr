using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Documents;

/// <param name="Reason">Mandatory, shown in the audit trail and on the voided print.</param>
/// <param name="RowVersion">The version the owner was looking at, sent back unchanged (D4).</param>
public sealed record VoidDocumentRequest(string? Reason, int? RowVersion);

public sealed record VoidDocumentResponse(long Id, int RowVersion);

/// <summary>
/// D6: posted documents are never edited or deleted; the owner voids them with a reason.
/// No document type can be voided yet, so every docType answers 404. Sales invoices exist, but join only with the void
/// migration, which also puts their tags back in stock: a <see cref="DocumentRepository{TEntity}"/> for them today
/// would void the bill and leave its tags SOLD forever.
/// </summary>
[ApiController]
[Route("api/documents")]
public sealed class DocumentsController(IEnumerable<IVoidableDocument> documents) : ControllerBase
{
    [HttpPost("{docType}/{id:long}/void")]
    [RequirePermission(Permissions.DocumentsVoid)] // and the OWNER check inside the void transaction (D6)
    public async Task<ActionResult<ApiResponse<VoidDocumentResponse>>> Void(
        string docType,
        long id,
        [FromBody] VoidDocumentRequest request,
        CancellationToken ct)
    {
        // Validate the body before revealing which document types exist.
        if (string.IsNullOrWhiteSpace(request.Reason)) AppErrors.Validation(MessageCodes.VoidReasonRequired, field: "reason");
        if (request.RowVersion is null) AppErrors.Validation(MessageCodes.FieldRequired, field: "rowVersion");

        var document = documents.FirstOrDefault(d => string.Equals(d.DocType, docType, StringComparison.Ordinal));
        if (document is null) AppErrors.NotFound(MessageCodes.NotFound, new { DocType = docType });

        // Owner check, status and version checks all happen inside the void transaction.
        var version = await document.VoidAsync(id, request.RowVersion.Value, request.Reason, ct: ct);
        return Ok(ApiResponse<VoidDocumentResponse>.Ok(new VoidDocumentResponse(id, version), HttpContext.TraceIdentifier));
    }
}
