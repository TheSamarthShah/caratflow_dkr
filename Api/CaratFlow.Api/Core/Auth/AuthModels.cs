namespace CaratFlow.Api.Core.Auth;

/// <param name="BranchId">Optional. Omitted: the user's home branch (<c>core.users.branch_id</c>).
/// Any active branch of the client may be chosen.</param>
/// <param name="ClientCode">Not needed in single-client mode (D13): the capsule knows its client.</param>
public sealed record LoginRequest(
    string? ClientCode,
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
    string BranchName,
    string Role,
    IReadOnlyList<string> Permissions);

/// <summary>What the server sees for the current token. <c>DatabaseName</c> is <c>current_database()</c>.
/// <c>Permissions</c> lets the UI hide what the role may not do; the server enforces them regardless (D14).</summary>
public sealed record SessionInfo(
    long ClientId,
    string ClientCode,
    string UserId,
    long BranchId,
    string DatabaseName,
    string Role,
    IReadOnlyList<string> Permissions);

/// <summary>What the sign-in form needs before anyone is signed in.</summary>
/// <param name="ClientCodeRequired">False in single-client mode: the form asks only for login and password.</param>
public sealed record SignInOptions(bool ClientCodeRequired);
