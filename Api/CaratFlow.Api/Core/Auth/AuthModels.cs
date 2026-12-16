namespace CaratFlow.Api.Core.Auth;

/// <param name="BranchId">Optional. Omitted: the user's home branch (<c>core.users.branch_id</c>).
/// Any active branch of the client may be chosen.</param>
public sealed record LoginRequest(
    string ClientCode,
    string LoginName,
    string Password,
    long? BranchId = null);

public sealed record LoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    string ClientCode,
    string UserId,
    string FullName,
    long BranchId,
    string BranchName);

/// <summary>What the server sees for the current token. <c>DatabaseName</c> is <c>current_database()</c>.</summary>
public sealed record SessionInfo(
    long ClientId,
    string ClientCode,
    string UserId,
    long BranchId,
    string DatabaseName);
