using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace CaratFlow.Api.Core.Auth.Access;

/// <summary>The endpoint needs <see cref="Permission"/> (see <see cref="Permissions"/>).</summary>
public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

/// <summary>
/// <c>[RequirePermission(Permissions.RatesAdd)]</c> on a controller or action.
/// <para>
/// It implements <see cref="IAuthorizationRequirementData"/> (.NET 8): the attribute hands its requirement
/// straight to the authorization middleware, so no named policies and no custom IAuthorizationPolicyProvider
/// are needed. Deriving from <see cref="AuthorizeAttribute"/> keeps the "must be signed in" part.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute(string permission) : AuthorizeAttribute, IAuthorizationRequirementData
{
    public string Permission { get; } = permission;

    public IEnumerable<IAuthorizationRequirement> GetRequirements() => [new PermissionRequirement(Permission)];
}

/// <summary>Checks a <see cref="PermissionRequirement"/> against the access info the middleware loaded.</summary>
public sealed class PermissionHandler(IHttpContextAccessor httpContextAccessor) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var http = httpContextAccessor.HttpContext;
        if (http is null || context.User.Identity?.IsAuthenticated != true) return; // not met → challenge (401)

        // Scoped service of this request: already loaded by UserAccessMiddleware, so no extra query.
        var access = await http.RequestServices.GetRequiredService<IUserAccess>().GetAsync(http.RequestAborted);
        if (access.Has(requirement.Permission)) context.Succeed(requirement);
    }
}

/// <summary>
/// Turns an authorization "forbidden" into our usual envelope: 403 with <c>PERMISSION_DENIED</c>.
/// Throwing lets <c>UseExceptionHandler</c> write it like every other <see cref="AppException"/>.
/// </summary>
public sealed class PermissionResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Forbidden) AppErrors.Forbidden(MessageCodes.PermissionDenied);
        return _default.HandleAsync(next, context, policy, result);
    }
}
