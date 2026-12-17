namespace CaratFlow.Api.Core.Auth;

/// <param name="BranchId">Optional. Omitted: the user's home branch (<c>core.users.branch_id</c>).
/// Any active branch of the client may be chosen.</param>
/// <param name="ClientCode">Not needed in single-client mode (D13): the capsule knows its client.</param>
public sealed record LoginRequest(
    string? ClientCode,
    string LoginName,
    string Password,
    long? BranchId = null);

/// <summary>Answer of sign-in and refresh. The refresh token is NOT here: it travels only in the HttpOnly cookie.</summary>
/// <param name="Permissions">What the UI may offer (see <c>Permissions</c>). The server re-checks on every call.</param>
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
/// Role and permissions are read now (30 s cache), so the UI can catch up after a demotion.</summary>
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

/// <summary>"Change my password" (signed in): the current password, then the new one.</summary>
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>Sign-in after a reset (PASSWORD_CHANGE_REQUIRED): the temporary password plus the new one.</summary>
public sealed record ExpiredPasswordRequest(
    string? ClientCode,
    string LoginName,
    string Password,
    string NewPassword,
    long? BranchId = null);

/// <summary>A reset's temporary password, shown once to the OWNER/ADMIN who asked for it. Never logged.</summary>
public sealed record PasswordResetResponse(string TemporaryPassword);
