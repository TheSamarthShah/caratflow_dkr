namespace CaratFlow.Api.Common.Constants;

/// <summary>Values of <c>core.users.role</c>.</summary>
public static class Roles
{
    /// <summary>The provisioned owner of the client. The only role that may void a posted document (D6).</summary>
    public const string Owner = "OWNER";
    public const string Admin = "ADMIN";
    public const string Manager = "MANAGER";
    public const string Cashier = "CASHIER";
    public const string Auditor = "AUDITOR";

    /// <summary>A program that writes without a person (the day summary, D23). Inactive for ever, no login, never given to a user.</summary>
    public const string System = "SYSTEM";

    /// <summary>The roles a staff user may be given (the user master's role list).</summary>
    public static readonly IReadOnlyList<string> All = [Owner, Admin, Manager, Cashier, Auditor];

    /// <summary>Stored roles are upper-case, but a row typed in by hand may not be: compare normalised.</summary>
    public static bool IsOwner(string? role) => string.Equals(role?.Trim(), Owner, StringComparison.OrdinalIgnoreCase);
}
