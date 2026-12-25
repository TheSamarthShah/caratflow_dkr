using CaratFlow.Api.Common.DI;
using Microsoft.AspNetCore.Identity;

namespace CaratFlow.Api.Core.Auth;

/// <summary>
/// The one place a password is compared with a stored hash (PBKDF2, ASP.NET Core Identity's hasher). An interface so the
/// tests can count how many passwords were really tried (the sign-in throttle's promise, D14).
/// </summary>
public interface IPasswordHashCheck
{
    PasswordVerificationResult Verify(string storedHash, string password);
}

[Singleton]
public sealed class PasswordHashCheck : IPasswordHashCheck
{
    private static readonly PasswordHasher<ClientLoginUser> Hasher = new();
    private static readonly ClientLoginUser Marker = new();

    /// <summary>
    /// Verified instead of a real hash when there is nothing real to try (unknown login, or a blocked attempt): the same
    /// PBKDF2 work, so the response time doesn't tell whether a login exists or is blocked.
    /// </summary>
    private static readonly Lazy<string> Dummy = new(() => Hasher.HashPassword(Marker, Guid.NewGuid().ToString()));

    public static string DummyHash => Dummy.Value;

    /// <summary>True for the stand-in hash above (tests use it to tell a real try from the stand-in).</summary>
    public static bool IsDummy(string hash) => ReferenceEquals(hash, Dummy.Value) || hash == Dummy.Value;

    public static string Hash(string password) => Hasher.HashPassword(Marker, password);

    public PasswordVerificationResult Verify(string storedHash, string password) =>
        Hasher.VerifyHashedPassword(Marker, storedHash, password);
}
