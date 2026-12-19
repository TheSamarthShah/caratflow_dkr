using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace CaratFlow.Api.Common.Security;

/// <summary>The endpoint needs <see cref="Permission"/> (see <see cref="Permissions"/>).</summary>
public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

/// <summary>
/// <c>[RequirePermission(Permissions.RatesAdd)]</c> on a controller or action. It is an <see cref="AuthorizeAttribute"/>
/// (so a signed-in user is still required) that also implements <see cref="IAuthorizationRequirementData"/>
/// (.NET 8+): the attribute hands its own requirement to the authorization middleware, so no named policy
/// has to be registered per permission. Checked on the server; the UI hiding a button is only a convenience.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute(string permission) : AuthorizeAttribute, IAuthorizationRequirementData
{
    public string Permission { get; } = permission;

    public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new PermissionRequirement(Permission)];
}

/// <summary>Registered scoped in Program.cs: it reads the request's <see cref="IUserAccessService"/>.</summary>
public sealed class PermissionHandler(IUserAccessService access) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true) return; // → challenge (401)
        if ((await access.GetAsync()).Has(requirement.Permission)) context.Succeed(requirement);
    }
}

/// <summary>
/// Turns an authorization "forbidden" into the usual <see cref="ApiResponse{T}"/> envelope with
/// <c>PERMISSION_DENIED</c>, instead of an empty 403. Everything else goes to the default handler
/// (a challenge is answered by JwtBearer's OnChallenge with 401 <c>UNAUTHORIZED</c>).
/// </summary>
public sealed class ApiAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden && context.User.Identity?.IsAuthenticated == true)
        {
            var messages = context.RequestServices.GetRequiredService<MessageService>();
            var lang = context.Request.Headers.AcceptLanguage.FirstOrDefault() ?? "en";
            var msg = await messages.GetAsync(MessageCodes.PermissionDenied, lang, ct: context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail(context.TraceIdentifier, [msg]), context.RequestAborted);
            return;
        }
        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
