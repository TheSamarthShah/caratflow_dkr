using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Ledger;

/// <summary>Customers' accounts (D24): one customer's for everyone at the counter, the list of all who owe for few.</summary>
[ApiController]
[Route("api/accounts")]
public sealed class AccountsController(AccountService accounts) : ControllerBase
{
    /// <summary>Balance, limit and records with the same phone: what the bill screen shows once a customer is picked.</summary>
    [HttpGet("{partyId:long}/brief")]
    [RequirePermission(Permissions.UdhaarView)]
    public async Task<ActionResult<ApiResponse<AccountBrief>>> Brief(long partyId, CancellationToken ct) =>
        Ok(ApiResponse<AccountBrief>.Ok(await accounts.BriefAsync(partyId, ct), HttpContext.TraceIdentifier));

    [HttpGet("{partyId:long}")]
    [RequirePermission(Permissions.UdhaarView)]
    public async Task<ActionResult<ApiResponse<AccountDto>>> Get(long partyId, CancellationToken ct) =>
        Ok(ApiResponse<AccountDto>.Ok(await accounts.GetAsync(partyId, ct), HttpContext.TraceIdentifier));
}
