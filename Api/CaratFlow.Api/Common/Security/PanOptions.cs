using System.Globalization;
using Microsoft.Extensions.Options;

namespace CaratFlow.Api.Common.Security;

/// <summary>
/// Bound from the <c>Pan</c> config section. NEVER put values in appsettings*.json:
/// <list type="bullet">
/// <item>Development: <c>dotnet user-secrets set "Pan:Keys:1" "&lt;base64&gt;"</c> (stored outside the repo).</item>
/// <item>Servers: environment variables <c>Pan__ActiveKeyId</c>, <c>Pan__Keys__1</c>, <c>Pan__HmacKey</c>.</item>
/// </list>
/// Generate a key (PowerShell): <c>$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)</c>.
/// </summary>
public sealed class PanOptions
{
    public const string Section = "Pan";

    /// <summary>Key id written into new ciphertexts (1-255). Old ids stay in <see cref="Keys"/> to read old rows.</summary>
    public int ActiveKeyId { get; set; }

    /// <summary>Key id → base64 of a 32-byte master key. Per-client keys are derived from these (HKDF).</summary>
    public Dictionary<string, string> Keys { get; set; } = [];

    /// <summary>
    /// Base64 of a 32-byte master key for the lookup HMAC, separate from the encryption keys.
    /// It cannot be rotated without re-hashing every PAN (decrypt each, hash again), so keep it long-lived.
    /// </summary>
    public string HmacKey { get; set; } = "";
}

/// <summary>Checked when the web host starts (ValidateOnStart): a missing or malformed key stops startup.</summary>
public sealed class PanOptionsValidator : IValidateOptions<PanOptions>
{
    public ValidateOptionsResult Validate(string? name, PanOptions options)
    {
        var errors = new List<string>();

        foreach (var (id, value) in options.Keys)
        {
            if (!byte.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var keyId) || keyId == 0)
                errors.Add($"Pan:Keys:{id}: the key id must be 1-255.");
            else if (!IsKey(value))
                errors.Add($"Pan:Keys:{id}: must be base64 of exactly 32 bytes.");
        }

        if (options.ActiveKeyId is < 1 or > 255)
            errors.Add("Pan:ActiveKeyId is missing or not 1-255 (set it with user-secrets or the Pan__ActiveKeyId env var).");
        else if (!options.Keys.ContainsKey(options.ActiveKeyId.ToString(CultureInfo.InvariantCulture)))
            errors.Add($"Pan:Keys:{options.ActiveKeyId} (the active key) is missing.");

        if (!IsKey(options.HmacKey))
            errors.Add("Pan:HmacKey is missing or not base64 of exactly 32 bytes.");

        // Messages name the setting, never its value.
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    internal static bool IsKey(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return false;
        Span<byte> buffer = stackalloc byte[33];
        return Convert.TryFromBase64String(base64, buffer, out var written) && written == 32;
    }
}
