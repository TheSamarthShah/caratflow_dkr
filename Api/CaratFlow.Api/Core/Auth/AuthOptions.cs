using System.Text;

namespace CaratFlow.Api.Core.Auth;

/// <summary>Bound from the <c>Session</c> config section: how long a sign-in lasts through refresh.</summary>
public sealed class RefreshSessionOptions
{
    public const string Section = "Session";

    /// <summary>A session unused for this long ends (the counter PC left signed in overnight).</summary>
    public int IdleHours { get; init; } = 12;

    /// <summary>Hard end after sign-in, however busy: in practice, one sign-in per working day.</summary>
    public int AbsoluteHours { get; init; } = 24;

    /// <summary>
    /// How long a just-replaced refresh token is still accepted. Covers two tabs sending the same cookie at once,
    /// and a retry after a lost response (the client retries after 5, 10 and 30 s, so all three fit). While the
    /// replacement was never used the retry also gets a new cookie (see RefreshTokenService). Later = reuse = theft.
    /// </summary>
    public int ReuseGraceSeconds { get; init; } = 60;

    public TimeSpan Idle => TimeSpan.FromHours(IdleHours);
    public TimeSpan Absolute => TimeSpan.FromHours(AbsoluteHours);
    public TimeSpan ReuseGrace => TimeSpan.FromSeconds(ReuseGraceSeconds);
}

/// <summary>Startup check of the JWT signing key: a missing or weak key stops the API with a clear message.</summary>
public static class JwtKeyCheck
{
    private const string HowTo =
        "Set JWT_SIGNING_KEY in .env (docker compose passes it to the API as Jwt__SigningKey; " +
        "for `dotnet run` use: dotnet user-secrets set \"Jwt:SigningKey\" \"<key>\"). Generate one with PowerShell: " +
        "$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)";

    /// <summary>Throws <see cref="InvalidOperationException"/> naming the setting, never its value.</summary>
    public static void Ensure(JwtOptions options, bool isDevelopment)
    {
        var key = options.SigningKey?.Trim() ?? "";
        if (key.Length == 0)
            throw new InvalidOperationException("JWT signing key is missing. " + HowTo);
        if (key.StartsWith("replace_with", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("JWT signing key is still the .env.example placeholder. " + HowTo);
        if (Encoding.UTF8.GetByteCount(key) < 32)
            throw new InvalidOperationException("JWT signing key is too short (HS256 needs at least 32 bytes). " + HowTo);
        if (!isDevelopment && key.StartsWith("dev-only", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("JWT signing key is the development key, outside Development. " + HowTo);
    }
}
