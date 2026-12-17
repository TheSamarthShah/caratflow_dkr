using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using CaratFlow.Api.Core.Auth;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Users;

/// <summary>Staff users master (D14): list, get, save (add/update, never delete) and password reset.</summary>
[ApiController]
[Route("api/users")]
[RequirePermission(Permissions.UsersManage)]
public sealed class UsersController(UserService users, PasswordService passwords) : ControllerBase
{
    [HttpPost("list")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<UserListItem>>>> List(
        [FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await users.ListAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<UserListItem>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<ApiResponse<UserDto>>> Get(string id, CancellationToken ct) =>
        Ok(ApiResponse<UserDto>.Ok(await users.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("save")]
    public async Task<ActionResult<ApiResponse<UserSaveResponse>>> Save(
        [FromBody] SaveObj<UserSaveItem> changes, CancellationToken ct)
    {
        // no-store: adding a user answers with the first (temporary) password; nothing may cache it.
        Response.Headers.CacheControl = "no-store";
        return Ok(ApiResponse<UserSaveResponse>.Ok(await users.SaveAsync(changes, ct), HttpContext.TraceIdentifier));
    }

    /// <summary>A temporary password, returned once; the user must change it at the next sign-in.</summary>
    [HttpPost("{id}/reset-password")]
    public async Task<ActionResult<ApiResponse<PasswordResetResponse>>> ResetPassword(string id, CancellationToken ct)
    {
        // no-store: the body holds a password; no browser or proxy cache may keep a copy.
        Response.Headers.CacheControl = "no-store";
        var temporary = await passwords.ResetAsync(id, ct);
        return Ok(ApiResponse<PasswordResetResponse>.Ok(new PasswordResetResponse(temporary), HttpContext.TraceIdentifier));
    }
}
