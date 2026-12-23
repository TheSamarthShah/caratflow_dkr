using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Core.Auth;
using Dapper;

namespace CaratFlow.Api.Core.Clients;

/// <summary>
/// DEVELOPMENT ONLY. Fills the DEV client with made-up masters and stock (Database/Client/Dev/DemoData.sql): a second
/// branch, one user per role, parties, rates and IN_STOCK tags. Every part skips what is already there, so it runs on
/// every start and never overwrites a row changed in the app. Switched on by <c>DevClient:DemoData</c>.
/// </summary>
public static class DevDemoData
{
    private const string ResourceName = "CaratFlow.Api.Database.Dev.DemoData.sql";

    /// <summary>The demo users created by the script; each gets a login with the dev admin password.</summary>
    private static readonly string[] DemoUsers = ["admin2", "manager", "cashier", "auditor", "mumbai"];

    public static async Task SeedAsync(ControlDb controlDb, IDbConnectionFactory factory, DevClientOptions options)
    {
        await using (var conn = await factory.DataSourceFor(options.DbName).OpenConnectionAsync())
        await using (var tx = await conn.BeginTransactionAsync())
        {
            // Transaction-local acting user and branch (D3), as for an API request: audit columns + change history.
            await conn.ExecuteAsync("""
                SELECT set_config('app.current_user_id', 'admin', true),
                       set_config('app.current_branch_id',
                                  (SELECT id::text FROM core.branches WHERE is_default ORDER BY id LIMIT 1), true)
                """, transaction: tx);
            await conn.ExecuteAsync(await ReadScriptAsync(), transaction: tx);
            await tx.CommitAsync();
        }

        // Logins only for demo users that really exist under that id (a user of yours with the same
        // username but another id is skipped by the script, so no login may point at a missing user).
        string[] existing;
        await using (var conn = await factory.DataSourceFor(options.DbName).OpenConnectionAsync())
            existing = (await conn.QueryAsync<string>(
                "SELECT id FROM core.users WHERE id = ANY(@Ids) AND id = username", new { Ids = DemoUsers })).ToArray();
        if (existing.Length == 0 || string.IsNullOrWhiteSpace(options.Password)) return;

        await using var control = await controlDb.OpenAsync();
        await control.ExecuteAsync("""
            INSERT INTO control.client_login (client_id, login_name, user_id, password_hash)
            SELECT c.id, u, u, @Hash
            FROM control.client c CROSS JOIN unnest(@Users::text[]) AS u
            WHERE c.code = @Code
            ON CONFLICT DO NOTHING
            """,
            new { Code = options.Code.ToUpperInvariant(), Users = existing, Hash = LoginService.HashPassword(options.Password) });
    }

    private static async Task<string> ReadScriptAsync()
    {
        await using var stream = typeof(DevDemoData).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
