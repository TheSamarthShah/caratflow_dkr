using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Inventory.Import;

/// <summary>
/// Stock from a CSV file (D25), into the signed-in branch only. The file is the request's body as it is, not a form upload:
/// ASP.NET Core would write a larger form file to the server's disk, and a file that was not imported is stored nowhere.
/// </summary>
[ApiController]
[Route("api/stock/import")]
[RequirePermission(Permissions.StockImport)]
public sealed class StockImportController(StockImportService imports, StockImportRepository repository) : ControllerBase
{
    [HttpGet("setup")]
    public async Task<ActionResult<ApiResponse<StockImportSetup>>> Setup(CancellationToken ct) =>
        Ok(ApiResponse<StockImportSetup>.Ok(await imports.SetupAsync(ct), HttpContext.TraceIdentifier));

    /// <summary>Reads the whole file and writes nothing. Always 200: the problems are the answer.</summary>
    [HttpPost("check")]
    public async Task<ActionResult<ApiResponse<StockImportCheck>>> Check(CancellationToken ct) =>
        Ok(ApiResponse<StockImportCheck>.Ok(
            await imports.CheckAsync(await BodyAsync(ct), Request.Headers.AcceptLanguage.FirstOrDefault() ?? "en", ct), HttpContext.TraceIdentifier));

    [HttpPost]
    public async Task<ActionResult<ApiResponse<StockImportResult>>> Import(
        [FromQuery] Guid key, [FromQuery] string? fingerprint, [FromQuery] string? fileName, CancellationToken ct) =>
        Ok(ApiResponse<StockImportResult>.Ok(await imports.ImportAsync(await BodyAsync(ct), key, fingerprint, fileName, ct), HttpContext.TraceIdentifier));

    [HttpPost("list")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StockImportListItem>>>> List([FromBody] StockImportListRequest request, CancellationToken ct)
    {
        var page = await repository.ListAsync(request, ct);
        return Ok(ApiResponse<IReadOnlyList<StockImportListItem>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [HttpPost("{id:long}/pieces")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StockImportPiece>>>> Pieces(long id, [FromBody] StockImportListRequest request, CancellationToken ct)
    {
        var page = await imports.PiecesAsync(id, request, ct);
        return Ok(ApiResponse<IReadOnlyList<StockImportPiece>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    /// <summary>The body, but never more than one byte over the limit: that is enough to know that it is too big.</summary>
    private async Task<byte[]> BodyAsync(CancellationToken ct)
    {
        const int limit = StockImportFile.MaxBytes + 1;
        if (Request.ContentLength > StockImportFile.MaxBytes) return new byte[limit];
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while (bytes.Length < limit && (read = await Request.Body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit - bytes.Length)), ct)) > 0)
            bytes.Write(buffer, 0, read);
        return bytes.ToArray();
    }
}
