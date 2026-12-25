using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Ledger;

/// <summary>Customers' accounts (D24): one customer's for everyone at the counter, the list of all who owe for few.</summary>
[ApiController]
[Route("api/accounts")]
public sealed class AccountsController(AccountService accounts, OpeningService openings, OwingList owing) : ControllerBase
{
    /// <summary>Everyone who owes, with phone numbers: not for the counter (<c>udhaar.list</c>).</summary>
    [HttpPost("owing")]
    [RequirePermission(Permissions.UdhaarList)]
    public async Task<ActionResult<ApiResponse<OwingResponse>>> Owing([FromBody] OwingRequest request, CancellationToken ct)
    {
        var (response, meta) = await owing.QueryAsync(request, ct);
        return Ok(ApiResponse<OwingResponse>.Ok(response, HttpContext.TraceIdentifier, pagination: meta));
    }

    /// <summary>Balance, limit and records with the same phone: what the bill screen shows once a customer is picked.</summary>
    [HttpGet("{partyId:long}/brief")]
    [RequirePermission(Permissions.UdhaarView)]
    public async Task<ActionResult<ApiResponse<AccountBrief>>> Brief(long partyId, CancellationToken ct) =>
        Ok(ApiResponse<AccountBrief>.Ok(await accounts.BriefAsync(partyId, ct), HttpContext.TraceIdentifier));

    [HttpGet("{partyId:long}")]
    [RequirePermission(Permissions.UdhaarView)]
    public async Task<ActionResult<ApiResponse<AccountDto>>> Get(long partyId, CancellationToken ct) =>
        Ok(ApiResponse<AccountDto>.Ok(await accounts.GetAsync(partyId, ct), HttpContext.TraceIdentifier));

    /// <summary>What the customer owed before CaratFlow. Safe to send again.</summary>
    [HttpPost("{partyId:long}/opening")]
    [RequirePermission(Permissions.UdhaarOpening)]
    public async Task<ActionResult<ApiResponse<AccountDto>>> Opening(long partyId, [FromBody] OpeningRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AccountDto>.Ok(await openings.SaveAsync(partyId, request, ct), HttpContext.TraceIdentifier));

    [HttpPost("{partyId:long}/opening/correct")]
    [RequirePermission(Permissions.UdhaarOpening)]
    public async Task<ActionResult<ApiResponse<AccountDto>>> CorrectOpening(long partyId, [FromBody] CorrectOpeningRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AccountDto>.Ok(await openings.CorrectAsync(partyId, request, ct), HttpContext.TraceIdentifier));
}
