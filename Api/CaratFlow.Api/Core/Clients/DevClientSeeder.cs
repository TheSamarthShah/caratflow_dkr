using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Core.Auth;
using Dapper;
using DbUp;

namespace CaratFlow.Api.Core.Clients;

/// <summary>Bound from the <c>DevClient</c> config section (appsettings.Development.json only).</summary>
public sealed class DevClientOptions
{
    public string Code { get; init; } = "DEV";
    public string Name { get; init; } = "Development";
    public string DbName { get; init; } = "caratflow";
    public string LoginName { get; init; } = "admin";
    public string Password { get; init; } = "";
    /// <summary>Also load the demo masters and stock (<see cref="DevDemoData"/>). Needs <see cref="Password"/> (the admin user).</summary>
    public bool DemoData { get; init; }
}

/// <summary>
/// DEVELOPMENT ONLY. Registers the local client database as client <c>DEV</c> and gives it one
/// admin login, so the app can be used locally before real client provisioning exists.
/// Every insert is <c>ON CONFLICT DO NOTHING</c>: it never changes an existing password or client.
/// </summary>
public static class DevClientSeeder
{
    /// <summary>Step 1, before client migrations: the client row, and the database if missing.</summary>
    public static async Task RegisterAsync(ControlDb controlDb, IDbConnectionFactory factory, DevClientOptions options)
    {
        await using var conn = await controlDb.OpenAsync();
        await conn.ExecuteAsync("""
            INSERT INTO control.client (code, name, db_name)
            VALUES (@Code, @Name, @DbName)
            ON CONFLICT DO NOTHING
            """, new { Code = options.Code.ToUpperInvariant(), options.Name, options.DbName });

        EnsureDatabase.For.PostgresqlDatabase(factory.ConnectionStringFor(options.DbName));
    }

    /// <summary>Step 2, after client migrations: the OWNER user in the client DB and its login.</summary>
    public static async Task EnsureAdminAsync(ControlDb controlDb, IDbConnectionFactory factory, DevClientOptions options)
    {
        await EnsureShopDetailsAsync(factory, options);
        if (string.IsNullOrWhiteSpace(options.Password)) return;

        const string userId = "admin";
        await using (var clientConn = await factory.DataSourceFor(options.DbName).OpenConnectionAsync())
        {
            await clientConn.ExecuteAsync("""
                INSERT INTO core.users (id, branch_id, username, full_name, role)
                SELECT @UserId, b.id, @UserId, 'Administrator', 'OWNER'
                FROM core.branches b
                WHERE b.is_default
                ORDER BY b.id
                LIMIT 1
                ON CONFLICT DO NOTHING
                """, new { UserId = userId });
        }

        await using var conn = await controlDb.OpenAsync();
        await conn.ExecuteAsync("""
            INSERT INTO control.client_login (client_id, login_name, user_id, password_hash)
            SELECT c.id, @LoginName, @UserId, @Hash
            FROM control.client c
            WHERE c.code = @Code
            ON CONFLICT DO NOTHING
            """,
            new
            {
                Code = options.Code.ToUpperInvariant(),
                LoginName = options.LoginName.ToLowerInvariant(),
                UserId = userId,
                Hash = LoginService.HashPassword(options.Password),
            });

        // After the admin: the demo rows are written as (and FK to) user 'admin'.
        if (options.DemoData) await DevDemoData.SeedAsync(controlDb, factory, options);
    }

    /// <summary>
    /// The default branch gets made-up shop details where it has none, so local bills can be posted (posting refuses
    /// a branch without them: SHOP_DETAILS_MISSING). The GSTIN is fake and matches the branch's state. A value already
    /// there, typed on the Branches master, is never overwritten.
    /// </summary>
    private static async Task EnsureShopDetailsAsync(IDbConnectionFactory factory, DevClientOptions options)
    {
        await using var conn = await factory.DataSourceFor(options.DbName).OpenConnectionAsync();
        await conn.ExecuteAsync("""
            UPDATE core.branches
            SET legal_name = COALESCE(legal_name, 'Development Jewellers Pvt Ltd'),
                address    = COALESCE(address, '1 Test Bazaar'),
                city       = COALESCE(city, 'Ahmedabad'),
                pincode    = COALESCE(pincode, '380001'),
                gstin      = COALESCE(gstin, state_code || 'AAAAA0000A1Z5')
            WHERE is_default AND state_code IS NOT NULL
              AND (legal_name IS NULL OR address IS NULL OR city IS NULL OR pincode IS NULL OR gstin IS NULL)
            """);
    }
}
