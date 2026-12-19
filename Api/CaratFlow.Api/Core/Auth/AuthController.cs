using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Common.Services;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Core.Auth;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    LoginService loginService,
    RefreshTokenService refreshTokens,
    MessageService messages,
    IOptions<ClientModeOptions> clientMode) : ControllerBase
{
    /// <summary>
    /// Refresh and sign-out need this header. A cross-site form or link cannot add a custom header, so it is a
    /// second guard against CSRF next to SameSite=Strict (which already keeps the cookie off cross-site requests).
    /// </summary>
    public const string RefreshHeader = "X-CF-Refresh";

    /// <summary>The cookie goes only to /api/auth/*: never to ordinary API calls, never readable by scripts.</summary>
    public const string CookiePath = "/api/auth";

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
        var result = await loginService.LoginAsync(request, HttpContext.Connection.RemoteIpAddress, ct);
        SetRefreshCookie(result.RefreshToken!, result.RefreshExpiresAt);
        return Ok(ApiResponse<LoginResponse>.Ok(result.Response, HttpContext.TraceIdentifier));
    }

    /// <summary>New access token from the refresh cookie (rotated). 401 = the session is over: sign in again.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<LoginResponse>>> Refresh(CancellationToken ct)
    {
        var token = Request.Cookies[RefreshTokenService.CookieName];
        if (!Request.Headers.ContainsKey(RefreshHeader) || string.IsNullOrEmpty(token))
            AppErrors.Unauthorized(MessageCodes.Unauthorized);

        SignInResult result;
        try
        {
            result = await refreshTokens.RotateAsync(token, ct);
        }
        catch (AppException ex) when (ex.StatusCode == StatusCodes.Status401Unauthorized)
        {
            // Answered here, not by rethrowing: the exception handler clears the response headers, and with them
            // the cookie deletion. A dead cookie should not be sent again on every page load.
            DeleteRefreshCookie();
            var lang = Request.Headers.AcceptLanguage.FirstOrDefault() ?? "en";
            var msg = await messages.GetAsync(MessageCodes.Unauthorized, lang, ct: ct);
            return Unauthorized(ApiResponse<LoginResponse>.Fail(HttpContext.TraceIdentifier, [msg]));
        }

        // null = grace path where the replacement was already used: the browser already holds the newer cookie.
        if (result.RefreshToken is not null) SetRefreshCookie(result.RefreshToken, result.RefreshExpiresAt);
        return Ok(ApiResponse<LoginResponse>.Ok(result.Response, HttpContext.TraceIdentifier));
    }

    /// <summary>
    /// Change my password (signed in, current password required). Every other session of this login ends; this
    /// device gets a new refresh cookie and access token. Here under /api/auth so the response can set the cookie.
    /// </summary>
    [HttpPost("password")]
    [Authorize]
    public async Task<ActionResult<ApiResponse<LoginResponse>>> ChangePassword(
        [FromBody] ChangePasswordRequest request, [FromServices] PasswordService passwords, CancellationToken ct)
    {
        var result = await passwords.ChangeOwnAsync(request, HttpContext.Connection.RemoteIpAddress, ct);
        SetRefreshCookie(result.RefreshToken!, result.RefreshExpiresAt);
        return Ok(ApiResponse<LoginResponse>.Ok(result.Response, HttpContext.TraceIdentifier));
    }

    /// <summary>After PASSWORD_CHANGE_REQUIRED: the temporary password plus a new one; signs in like login.</summary>
    [HttpPost("password/expired")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<LoginResponse>>> ChangeExpiredPassword(
        [FromBody] ExpiredPasswordRequest request, CancellationToken ct)
    {
        var result = await loginService.ChangeExpiredPasswordAsync(request, HttpContext.Connection.RemoteIpAddress, ct);
        SetRefreshCookie(result.RefreshToken!, result.RefreshExpiresAt);
        return Ok(ApiResponse<LoginResponse>.Ok(result.Response, HttpContext.TraceIdentifier));
    }

    /// <summary>Ends the session on the server (the refresh token stops working) and drops the cookie.</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<bool>>> Logout(CancellationToken ct)
    {
        if (!Request.Headers.ContainsKey(RefreshHeader)) AppErrors.Unauthorized(MessageCodes.Unauthorized);
        var token = Request.Cookies[RefreshTokenService.CookieName];
        if (!string.IsNullOrEmpty(token)) await refreshTokens.SignOutAsync(token, ct);
        DeleteRefreshCookie();
        return Ok(ApiResponse<bool>.Ok(true, HttpContext.TraceIdentifier));
    }

    private void SetRefreshCookie(string token, DateTimeOffset expiresAt) =>
        Response.Cookies.Append(RefreshTokenService.CookieName, token, CookieOptions(expiresAt));

    private void DeleteRefreshCookie() =>
        Response.Cookies.Delete(RefreshTokenService.CookieName, CookieOptions(null));

    /// <summary>HttpOnly: scripts (and so XSS) cannot read it. Secure: HTTPS only. SameSite=Strict: never sent on
    /// a request that starts on another site.</summary>
    private static CookieOptions CookieOptions(DateTimeOffset? expiresAt) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = CookiePath,
        Expires = expiresAt,
        IsEssential = true,
    };
}

/// <summary>The current session as the server sees it. Also proves which database a token opens.</summary>
[ApiController]
[Route("api/session")]
public sealed class SessionController(IClientContext clientContext, IClientDb db, IUserAccessService access) : ControllerBase
{
    [HttpGet("me")]
    public async Task<ActionResult<ApiResponse<SessionInfo>>> Me(CancellationToken ct)
    {
        var client = await clientContext.GetClientAsync(ct);

        await using var conn = await db.OpenAsync(ct);
        var dbName = await conn.ExecuteScalarAsync<string>(
            new CommandDefinition("SELECT current_database()", cancellationToken: ct));

        var user = await access.GetAsync(ct);
        var info = new SessionInfo(
            client.Id, client.Code, clientContext.UserId, clientContext.BranchId, dbName!,
            user.Role, [.. user.Permissions.Order(StringComparer.Ordinal)]);
        return Ok(ApiResponse<SessionInfo>.Ok(info, HttpContext.TraceIdentifier));
    }
}
