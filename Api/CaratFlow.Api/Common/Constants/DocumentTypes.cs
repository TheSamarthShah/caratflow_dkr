namespace CaratFlow.Api.Common.Constants;

/// <summary>
/// Server-registered document type names: the <c>{docType}</c> of <c>api/documents/{docType}/{id}/void</c> and the
/// <c>ref_doc_type</c> of a SALE stock movement. The client names a document type, never a table.
/// </summary>
public static class DocumentTypes
{
    /// <summary>
    /// A sales invoice (migration 112, D18). Must match the text the POST check compares the claim's movement
    /// against (<c>m.ref_doc_type = 'sales.invoice'</c>), or every posted bill fails with CFV03.
    /// </summary>
    public const string SalesInvoice = "sales.invoice";
}
