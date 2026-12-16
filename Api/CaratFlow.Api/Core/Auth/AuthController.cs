using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Auth.Access;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Core.Auth;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(LoginService loginService, IOptions<ClientModeOptions> clientMode) : ControllerBase
{
    /// <summary>Anonymous: tells the sign-in form whether to ask for a client code. Reveals no client names.</summary>
    [HttpGet("options")]
    [AllowAnonymous]
    public ActionResult<ApiResponse<SignInOptions>> Options() =>
        Ok(ApiResponse<SignInOptions>.Ok(new SignInOptions(clientMode.Value.SingleClientCode is null), HttpContext.TraceIdentifier));

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<LoginResponse>>> Login(
        [FromBody] LoginRequest request,
        CancellationToken ct)
    {
        var result = await loginService.LoginAsync(request, ct);
        return Ok(ApiResponse<LoginResponse>.Ok(result, HttpContext.TraceIdentifier));
    }
}

/// <summary>The current session as the server sees it. Also proves which database a token opens.</summary>
[ApiController]
[Route("api/session")]
public sealed class SessionController(IClientContext clientContext, IClientDb db, IUserAccess access) : ControllerBase
{
    [HttpGet("me")]
    public async Task<ActionResult<ApiResponse<SessionInfo>>> Me(CancellationToken ct)
    {
        var client = await clientContext.GetClientAsync(ct);

        await using var conn = await db.OpenAsync(ct);
        var dbName = await conn.ExecuteScalarAsync<string>(
            new CommandDefinition("SELECT current_database()", cancellationToken: ct));

        var me = await access.GetAsync(ct);
        var info = new SessionInfo(client.Id, client.Code, clientContext.UserId, clientContext.BranchId, dbName!,
            me.Role, [.. me.Permissions.Order(StringComparer.Ordinal)]);
        return Ok(ApiResponse<SessionInfo>.Ok(info, HttpContext.TraceIdentifier));
    }
}
