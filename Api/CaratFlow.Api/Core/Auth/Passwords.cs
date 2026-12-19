using System.Security.Cryptography;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Validation;
using Dapper;

namespace CaratFlow.Api.Core.Auth;

/// <summary>
/// Password rules (D14): at least 8 and at most 128 characters, no symbol or digit rules. Length is what makes a
/// password hard to guess; composition rules mostly produce "Password@1". The maximum only bounds the PBKDF2 work.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    /// <summary>
    /// Temporary passwords leave out look-alikes (0/O, 1/l/I): an owner reads them out or writes them on paper.
    /// 10 characters of 55 ≈ 58 bits, plenty for a password that must be changed at the next sign-in.
    /// </summary>
    private const string TemporaryAlphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int TemporaryLength = 10;

    /// <summary>422 with INLINE errors on <paramref name="field"/>. Whitespace counts: a password is never trimmed.</summary>
    public static void Validate(string? newPassword, string? currentPassword, string field = "newPassword")
    {
        var errors = new FieldErrors();
        var length = newPassword?.Length ?? 0;
        if (length < MinLength) errors.Add(MessageCodes.PasswordTooShort, field, new { min = MinLength });
        else if (length > MaxLength) errors.Add(MessageCodes.PasswordTooLong, field, new { max = MaxLength });
        else if (newPassword == currentPassword) errors.Add(MessageCodes.PasswordSameAsCurrent, field);
        errors.ThrowIfAny();
    }

    /// <summary>RandomNumberGenerator.GetString (.NET 8+): cryptographic RNG, no modulo bias.</summary>
    public static string GenerateTemporary() => RandomNumberGenerator.GetString(TemporaryAlphabet, TemporaryLength);
}

/// <summary>Who makes the change, for the client DB audit columns (D3). null = a system tool (the CLI).</summary>
public sealed record PasswordActor(string UserId, long BranchId);

/// <summary>
/// The ONE write path for a new password: change, forced change and reset (API), and <c>user reset-password</c>
/// (CLI). Static with explicit dependencies so the CLI can use it without the web host.
/// <para>
/// Two databases, no distributed transaction. Order (D14):
/// <list type="number">
/// <item>Client DB: <c>core.users.tokens_valid_after = now</c>. Every access token issued before stops working
/// (within the 30 s role cache; at once on this API instance once the caller drops the cache entry).</item>
/// <item>Control DB: the new hash and <c>must_change_password</c>. The login trigger (control migration 003)
/// revokes every refresh session of the login in the same transaction.</item>
/// <item><see cref="RefreshTokenService.RevokeAllForLoginAsync(ControlDb, TimeProvider, long, string, CancellationToken)"/>:
/// the explicit revoke, so this keeps working even if that trigger is ever dropped.</item>
/// </list>
/// If step 2 fails after step 1, the user is signed out everywhere but keeps the old password: the safe side.
/// Retrying is harmless (every step can run again).
/// </para>
/// </summary>
public static class PasswordWriter
{
    /// <returns>The login id (created when the user had none: a user whose login write failed gets it here).</returns>
    public static async Task<long> WriteAsync(
        ControlDb controlDb, IDbConnectionFactory clientDbs, TimeProvider time,
        long clientId, string dbName, string userId, string newPassword, bool mustChange,
        PasswordActor? actor, CancellationToken ct)
    {
        var now = time.GetUtcNow();

        await using (var conn = await clientDbs.DataSourceFor(dbName).OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            if (actor is not null) await ClientDb.SetSessionContextAsync(tx, actor.UserId, actor.BranchId, ct);
            var found = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE core.users SET tokens_valid_after = @Now WHERE id = @UserId",
                new { Now = now, UserId = userId }, tx, cancellationToken: ct));
            if (found == 0) AppErrors.NotFound(MessageCodes.UserNotFound, new { Id = userId });
            await tx.CommitAsync(ct);
        }

        long loginId;
        await using (var conn = await controlDb.OpenAsync(ct))
        {
            // Login name = user id for users made by the user master; an existing login keeps its name.
            loginId = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO control.client_login (client_id, login_name, user_id, password_hash, must_change_password, updated_at)
                VALUES (@ClientId, @UserId, @UserId, @Hash, @MustChange, @Now)
                ON CONFLICT (client_id, user_id) DO UPDATE
                SET password_hash = EXCLUDED.password_hash,
                    must_change_password = EXCLUDED.must_change_password,
                    updated_at = EXCLUDED.updated_at
                RETURNING id
                """,
                new { ClientId = clientId, UserId = userId, Hash = LoginService.HashPassword(newPassword), MustChange = mustChange, Now = now },
                cancellationToken: ct));
        }

        await RefreshTokenService.RevokeAllForLoginAsync(controlDb, time, loginId, SessionRevokeReason.PasswordChanged, ct);
        return loginId;
    }
}
