using System.Globalization;
using System.Text;
using CaratFlow.Api.Common.Clients;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CaratFlow.Api.Core.Auth;

/// <summary>Bound from the <c>Jwt</c> config section. The signing key must come from secrets/env in production.</summary>
public sealed class JwtOptions
{
    public string Issuer { get; init; } = "caratflow";
    public string Audience { get; init; } = "caratflow-ui";
    public string SigningKey { get; init; } = "";

    /// <summary>Short-lived on purpose; the rotating refresh token (Core/Auth/Sessions) renews it.</summary>
    public int AccessTokenMinutes { get; init; } = 30;

    /// <summary>
    /// Called in Program.cs before anything else uses the key, so a server without a usable key fails its
    /// deploy with a message naming the setting (never its value) instead of failing the first sign-in.
    /// </summary>
    public void EnsureValid()
    {
        const string how = " Set JWT_SIGNING_KEY in .env (env var Jwt__SigningKey; user-secrets \"Jwt:SigningKey\" in development)." +
                           " Generate one with: openssl rand -base64 48";
        if (string.IsNullOrWhiteSpace(SigningKey))
            throw new InvalidOperationException("Jwt:SigningKey is missing." + how);
        if (SigningKey.StartsWith("replace_with", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Jwt:SigningKey is still the .env.example placeholder." + how);
        if (Encoding.UTF8.GetByteCount(SigningKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes." + how);
    }

    public SymmetricSecurityKey GetSigningKey()
    {
        var bytes = Encoding.UTF8.GetBytes(SigningKey);
        // HS256 needs at least 256 bits; a shorter key is brute-forceable.
        if (bytes.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes.");
        return new SymmetricSecurityKey(bytes);
    }

    public TokenValidationParameters ValidationParameters() => new()
    {
        ValidIssuer = Issuer,
        ValidAudience = Audience,
        IssuerSigningKey = GetSigningKey(),
        ValidateIssuerSigningKey = true,
        // Pin the algorithm: never accept "none" or an asymmetric alg with our secret as a public key.
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = ClientClaims.UserId,
    };
}

/// <summary>Issues access tokens. Registered as a singleton in Program.cs.</summary>
public sealed class JwtTokenService(JwtOptions options, TimeProvider time)
{
    // JsonWebTokenHandler is the newer, faster replacement for JwtSecurityTokenHandler (used by JwtBearer since .NET 8).
    private readonly JsonWebTokenHandler _handler = new();
    private readonly SigningCredentials _credentials = new(options.GetSigningKey(), SecurityAlgorithms.HmacSha256);

    /// <param name="clientCode">Carried next to the id: ids are only unique within one control DB, and each
    /// capsule has its own (D13). The API checks both, so a token can't open another capsule's client 1.</param>
    public (string Token, DateTimeOffset ExpiresAt) Issue(long clientId, string clientCode, string userId, long branchId)
    {
        var now = time.GetUtcNow();
        var expires = now.AddMinutes(options.AccessTokenMinutes);

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = _credentials,
            Claims = new Dictionary<string, object>
            {
                [ClientClaims.ClientId] = clientId.ToString(CultureInfo.InvariantCulture),
                [ClientClaims.ClientCode] = clientCode,
                [ClientClaims.UserId] = userId,
                [ClientClaims.BranchId] = branchId.ToString(CultureInfo.InvariantCulture),
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            },
        });
        return (token, expires);
    }
}
