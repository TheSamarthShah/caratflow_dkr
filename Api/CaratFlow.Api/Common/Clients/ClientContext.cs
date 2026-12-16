using System.Globalization;
using System.Security.Claims;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Common.Clients;

/// <summary>JWT claim names. Short on purpose: they travel with every request.</summary>
public static class ClientClaims
{
    public const string ClientId = "cid";
    public const string UserId = "uid";
    public const string BranchId = "bid";
    /// <summary>The client's code, checked against the stored record (ids alone repeat across capsules, D13).</summary>
    public const string ClientCode = "ccd";
}

/// <summary>Who is acting, for which client, at which branch: the current request's identity.</summary>
public interface IClientContext
{
    long ClientId { get; }
    string UserId { get; }
    long BranchId { get; }

    /// <summary>
    /// The client record. Throws 401 if the client no longer exists, 403 <c>CLIENT_SUSPENDED</c>
    /// if it is not active.
    /// </summary>
    ValueTask<ClientRecord> GetClientAsync(CancellationToken ct = default);
}

/// <summary>
/// Resolved ONLY from the validated JWT's claims. Never from headers, query strings or the body:
/// those are attacker-controlled, while claims are covered by the token signature.
/// Anything reading a client id from elsewhere would let a user of client A ask for client B.
/// </summary>
[Scoped]
public sealed class ClientContext(
    IHttpContextAccessor httpContextAccessor,
    ClientDirectory directory,
    IOptions<ClientModeOptions> clientMode) : IClientContext
{
    private (long ClientId, string UserId, long BranchId)? _claims;
    private ClientRecord? _client;

    public long ClientId => Claims.ClientId;
    public string UserId => Claims.UserId;
    public long BranchId => Claims.BranchId;

    public async ValueTask<ClientRecord> GetClientAsync(CancellationToken ct = default)
    {
        if (_client is not null) return _client;

        var client = await directory.GetAsync(ClientId, ct);
        if (client is null) AppErrors.Unauthorized(MessageCodes.Unauthorized);
        // The token must name this exact client: same id AND same code. In single-client mode it must also be
        // the capsule's own client. A token from another capsule (or an older token without the code) is a 401.
        var tokenCode = httpContextAccessor.HttpContext?.User.FindFirstValue(ClientClaims.ClientCode);
        if (!string.Equals(tokenCode, client.Code, StringComparison.Ordinal)) AppErrors.Unauthorized(MessageCodes.Unauthorized);
        var single = clientMode.Value.SingleClientCode;
        if (single is not null && !string.Equals(client.Code, single, StringComparison.Ordinal)) AppErrors.Unauthorized(MessageCodes.Unauthorized);
        if (!client.IsActive) AppErrors.Forbidden(MessageCodes.ClientSuspended);

        return _client = client;
    }

    private (long ClientId, string UserId, long BranchId) Claims => _claims ??= ReadClaims();

    private (long, string, long) ReadClaims()
    {
        var user = httpContextAccessor.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true) AppErrors.Unauthorized(MessageCodes.Unauthorized);

        var cid = ParseLong(user, ClientClaims.ClientId);
        var uid = user.FindFirstValue(ClientClaims.UserId);
        var bid = ParseLong(user, ClientClaims.BranchId);

        if (cid is null || bid is null || string.IsNullOrWhiteSpace(uid))
        {
            AppErrors.Unauthorized(MessageCodes.Unauthorized);
        }
        return (cid.Value, uid, bid.Value);
    }

    private static long? ParseLong(ClaimsPrincipal user, string type) =>
        long.TryParse(user.FindFirstValue(type), NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : null;
}

/// <summary>
/// Runs after authentication: every authenticated request checks its client is still active,
/// so a suspension blocks all endpoints, not only the ones that open the client database.
/// </summary>
public sealed class ClientStatusMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IClientContext clientContext)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            await clientContext.GetClientAsync(context.RequestAborted);
        }
        await next(context);
    }
}
