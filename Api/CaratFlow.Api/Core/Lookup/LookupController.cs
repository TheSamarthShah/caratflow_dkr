using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Auth.Access;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Lookup;

/// <summary>
/// The one common lookup endpoint (docs/cf-ui-design.md §6b). The UI's CfLookupSource calls it for every
/// lookup field; ids are registered in C# (<see cref="ILookupProvider"/>). Authenticated by the fallback policy.
/// </summary>
[ApiController]
[Route("api/lookup")]
public sealed class LookupController(LookupService lookups) : ControllerBase
{
    [RequirePermission(Permissions.LookupSearch)]
    [HttpPost("{id}")]
    public async Task<ActionResult<ApiResponse<LookupSearchResponse>>> Search(
        string id, [FromBody] LookupSearchRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LookupSearchResponse>.Ok(await lookups.SearchAsync(id, request, ct), HttpContext.TraceIdentifier));

    [RequirePermission(Permissions.LookupSearch)]
    [HttpPost("{id}/resolve")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<IDictionary<string, object?>>>>> Resolve(
        string id, [FromBody] LookupResolveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<IDictionary<string, object?>>>.Ok(
            await lookups.ResolveAsync(id, request, ct), HttpContext.TraceIdentifier));
}
