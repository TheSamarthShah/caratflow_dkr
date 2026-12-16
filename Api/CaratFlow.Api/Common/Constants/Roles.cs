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
}
