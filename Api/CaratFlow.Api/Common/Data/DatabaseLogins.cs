using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace CaratFlow.Api.Common.Data;

/// <summary>
/// The two database logins of a deployment (D17).
/// <list type="bullet">
/// <item><b>App</b> (<c>ConnectionStrings:Control</c> + <c>ConnectionStrings:ClientTemplate</c>): the running API,
/// as <see cref="DatabaseLogins.AppRole"/>. Owns nothing; data rights only (client script 111, control script 007).</item>
/// <item><b>Owner</b> (<c>ConnectionStrings:ControlOwner</c> + <c>ConnectionStrings:ClientTemplateOwner</c>): migrations,
/// seeds and the CLI. The API never uses it, except Development with <c>Database:MigrateOnStartup</c>.</item>
/// </list>
/// </summary>
public sealed record DatabaseConnections(string Control, string ClientTemplate, string? ControlOwner, string? ClientTemplateOwner)
{
    public bool HasOwner => !string.IsNullOrWhiteSpace(ControlOwner) && !string.IsNullOrWhiteSpace(ClientTemplateOwner);

    /// <summary>The app login's strings are required; the owner's are optional (CLI and Development only).</summary>
    public static DatabaseConnections FromConfiguration(IConfiguration configuration) => new(
        Required(configuration, "Control"),
        Required(configuration, "ClientTemplate"),
        Optional(configuration, "ControlOwner"),
        Optional(configuration, "ClientTemplateOwner"));

    private static string Required(IConfiguration configuration, string name) =>
        Optional(configuration, name) ?? throw new InvalidOperationException($"ConnectionStrings:{name} is missing.");

    // An empty value counts as missing: docker compose sets "ConnectionStrings__ControlOwner=" to switch it off.
    private static string? Optional(IConfiguration configuration, string name) =>
        configuration.GetConnectionString(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
}

public static partial class DatabaseLogins
{
    /// <summary>The API's login. Fixed: migrations 111 (client) and 007 (control) grant to this name.</summary>
    public const string AppRole = "caratflow_app";

    /// <summary>
    /// O2: the backup service's login (pg_dump). Read only: CONNECT, USAGE, SELECT (control script 008, client
    /// script 117). Never the API's: <see cref="AppRoleCheck"/> refuses to start on it.
    /// </summary>
    public const string BackupRole = "caratflow_backup";

    public const int MinAppPasswordLength = 16;

    /// <summary>
    /// Gives <see cref="AppRole"/> LOGIN and the password of <paramref name="appConnectionString"/>, over the
    /// owner's connection. Run by <c>migrate</c> after the control scripts (which create the role), so the
    /// password lives in one place: the app connection string (env <c>APP_DB_PASSWORD</c> in docker compose).
    /// <para>
    /// The server receives a SCRAM-SHA-256 verifier computed here, never the password itself, so the password
    /// cannot end up in the PostgreSQL log or in pg_stat_statements. Messages name the setting, never its value.
    /// </para>
    /// </summary>
    public static async Task EnsureAppLoginAsync(string ownerConnectionString, string appConnectionString, CancellationToken ct = default)
    {
        var app = new NpgsqlConnectionStringBuilder(appConnectionString);
        if (!string.Equals(app.Username, AppRole, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"ConnectionStrings:Control must sign in as '{AppRole}' (D17), not as another login.");
        var password = app.Password ?? "";
        CheckPassword(password, "the password of ConnectionStrings:Control (APP_DB_PASSWORD)");
        await SetLoginPasswordAsync(ownerConnectionString, AppRole, password, ct);
    }

    /// <summary>
    /// O2: gives <see cref="BackupRole"/> LOGIN and <paramref name="backupPassword"/> (env <c>BACKUP_DB_PASSWORD</c>,
    /// read by <c>migrate</c> from a compose secret file), the same way as the app's. Refused when it equals the
    /// owner's or the app's password: one leaked password must not open a second login.
    /// </summary>
    public static async Task EnsureBackupLoginAsync(
        string ownerConnectionString, string backupPassword, string? appConnectionString, CancellationToken ct = default)
    {
        CheckPassword(backupPassword, "BACKUP_DB_PASSWORD");
        var owner = new NpgsqlConnectionStringBuilder(ownerConnectionString).Password;
        var app = appConnectionString is null ? null : new NpgsqlConnectionStringBuilder(appConnectionString).Password;
        if (string.Equals(backupPassword, owner, StringComparison.Ordinal) || string.Equals(backupPassword, app, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "BACKUP_DB_PASSWORD must differ from POSTGRES_PASSWORD and APP_DB_PASSWORD. See .env.example for how to generate one.");
        await SetLoginPasswordAsync(ownerConnectionString, BackupRole, backupPassword, ct);
    }

    /// <summary>The .env.example placeholder, too short, or not printable ASCII: refused. Messages name the setting, never the value.</summary>
    private static void CheckPassword(string password, string setting)
    {
        if (password.StartsWith("replace_with", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{Capitalize(setting)} is still the .env.example placeholder.");
        if (password.Length < MinAppPasswordLength || !PrintableAscii().IsMatch(password))
            throw new InvalidOperationException(
                $"{Capitalize(setting)} must be at least {MinAppPasswordLength} " +
                "printable ASCII characters without spaces. See .env.example for how to generate one.");
    }

    private static string Capitalize(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// The server receives a SCRAM-SHA-256 verifier computed here, never the password itself, so the password
    /// cannot end up in the PostgreSQL log or in pg_stat_statements.
    /// </summary>
    private static async Task SetLoginPasswordAsync(string ownerConnectionString, string role, string password, CancellationToken ct)
    {
        var verifier = ScramSha256Verifier(password);
        // The verifier is base64 + '$' + ':' + digits only (checked), and the role one of our constants, so both are
        // safe inside the statement: ALTER ROLE takes no bind parameters.
        if (!VerifierShape().IsMatch(verifier)) throw new InvalidOperationException("Unexpected SCRAM verifier format.");

        await using var conn = new NpgsqlConnection(ownerConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"ALTER ROLE {role} WITH LOGIN PASSWORD '{verifier}'", conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// The stored form PostgreSQL itself keeps for <c>password_encryption = scram-sha-256</c> (RFC 5802/7677):
    /// <c>SCRAM-SHA-256$iterations:salt$StoredKey:ServerKey</c>. For printable ASCII, SASLprep changes nothing,
    /// so hashing the UTF-8 bytes matches what the server does at sign-in.
    /// </summary>
    internal static string ScramSha256Verifier(string password, byte[]? salt = null, int iterations = 4096)
    {
        salt ??= RandomNumberGenerator.GetBytes(16);
        // Rfc2898DeriveBytes.Pbkdf2 (.NET 6+): the one-shot static form, no disposable instance.
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
        // "..."u8 (C# 11): a UTF-8 byte literal, no Encoding call.
        var clientKey = HMACSHA256.HashData(salted, "Client Key"u8);
        var storedKey = SHA256.HashData(clientKey);
        var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
    }

    // [GeneratedRegex] (.NET 7+): the regex is compiled at build time by a source generator.
    [GeneratedRegex(@"^[\x21-\x7E]+$")]
    private static partial Regex PrintableAscii();

    [GeneratedRegex(@"^SCRAM-SHA-256\$\d+:[A-Za-z0-9+/=]+\$[A-Za-z0-9+/=]+:[A-Za-z0-9+/=]+$")]
    private static partial Regex VerifierShape();
}
