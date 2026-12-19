using CaratFlow.Api.Common.Security;
using Dapper;
using Npgsql;

namespace CaratFlow.Api.Core.Auth;

/// <summary>The client-DB half of sign-in and refresh: who the user is, where they work, what they may do.</summary>
internal static class ClientUsers
{
    internal sealed record UserRow(string Id, string FullName, long BranchId, bool IsActive, string Role);

    internal sealed record BranchRow(long Id, string Name);

    /// <param name="branchId">The branch to work in; null = the user's home branch. Only an active branch is returned.</param>
    internal static async Task<(UserRow? User, BranchRow? Branch)> LoadAsync(
        NpgsqlConnection conn, string userId, long? branchId, CancellationToken ct)
    {
        var user = await conn.QuerySingleOrDefaultAsync<UserRow>(new CommandDefinition(
            "SELECT id, full_name, branch_id, is_active, role FROM core.users WHERE id = @Id",
            new { Id = userId }, cancellationToken: ct));
        if (user is null) return (null, null);

        var branch = await conn.QuerySingleOrDefaultAsync<BranchRow>(new CommandDefinition(
            "SELECT id, name FROM core.branches WHERE id = @Id AND is_active",
            new { Id = branchId ?? user.BranchId }, cancellationToken: ct));
        return (user, branch);
    }

    /// <summary>A new access token plus what the UI shows and may do. Permissions are for display only: the
    /// server checks them again on every request, from the database.</summary>
    internal static LoginResponse BuildResponse(JwtTokenService tokens, long clientId, string clientCode, UserRow user, BranchRow branch)
    {
        var (token, expiresAt) = tokens.Issue(clientId, clientCode, user.Id, branch.Id);
        return new LoginResponse(
            token, expiresAt, clientCode, user.Id, user.FullName, branch.Id, branch.Name,
            user.Role, [.. RolePermissions.For(user.Role).Order(StringComparer.Ordinal)]);
    }
}
