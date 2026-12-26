using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Core.Clients;
using Dapper;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CaratFlow.Api.Tests.Infrastructure;

/// <summary>A provisioned test client: its control row, database, users and branches.</summary>
public sealed record TestClient(
    long Id,
    string Code,
    string DbName,
    string LoginName,
    string Password,
    string UserId,
    string SecondUserId,
    long HomeBranchId,
    long OtherBranchId);

/// <summary>
/// One throwaway PostgreSQL 18 server (same image as docker-compose) for the whole test run,
/// with the API started against it and three clients provisioned: A, B and C.
/// Testcontainers starts it in Docker and removes it afterwards, so tests can create and drop
/// databases freely without touching anyone's real data.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Password = "Test@12345";

    // A random owner password, so tests can assert that no message ever contains it (the default equals the user name).
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine")
        .WithPassword("Own" + Guid.NewGuid().ToString("N"))
        // The default is 100, 3 of them kept for the superuser. Every test host keeps its own connection pools, and pools
        // hold idle connections for minutes: a full run was measured at 97 of the 97 the app role may use, so one more
        // gave a 500 now and then.
        .WithCommand("-c", "max_connections=300")
        .Build();

    /// <summary>OWNER login (the container's superuser): migrations, the CLI, and raw-SQL test setup.</summary>
    public string ControlConnectionString { get; private set; } = "";

    /// <summary>OWNER login, host + credentials, no database: the shape of ConnectionStrings:ClientTemplateOwner.</summary>
    public string ClientTemplate { get; private set; } = "";

    /// <summary>
    /// The API's login, caratflow_app (D17): every test host runs on it, so the whole suite proves the grants
    /// are complete. Random password per run, set the way `migrate` sets it.
    /// </summary>
    public string AppControlConnectionString { get; private set; } = "";

    /// <summary>caratflow_app, host + credentials, no database: the shape of ConnectionStrings:ClientTemplate.</summary>
    public string AppClientTemplate { get; private set; } = "";

    /// <summary>O2: caratflow_backup (read only), host + credentials, no database. Random password per run.</summary>
    public string BackupClientTemplate { get; private set; } = "";

    /// <summary>A connection as caratflow_backup to <paramref name="dbName"/> (a client DB or caratflow_control).</summary>
    public NpgsqlConnection OpenBackup(string dbName) =>
        new(new NpgsqlConnectionStringBuilder(BackupClientTemplate) { Database = dbName }.ConnectionString);

    public CaratFlowApp App { get; private set; } = null!;
    public TestClient ClientA { get; private set; } = null!;
    public TestClient ClientB { get; private set; } = null!;
    public TestClient ClientC { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var server = new NpgsqlConnectionStringBuilder(_container.GetConnectionString());
        ClientTemplate = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = null }.ConnectionString;
        ControlConnectionString = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "caratflow_control" }.ConnectionString;

        // As in production (D17): the owner migrates and sets the app login's password; the API runs as caratflow_app.
        var appPassword = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        AppClientTemplate = new NpgsqlConnectionStringBuilder(ClientTemplate)
            { Username = DatabaseLogins.AppRole, Password = appPassword }.ConnectionString;
        AppControlConnectionString = new NpgsqlConnectionStringBuilder(AppClientTemplate) { Database = "caratflow_control" }.ConnectionString;
        DatabaseMigrator.MigrateControl(ControlConnectionString);
        await DatabaseLogins.EnsureAppLoginAsync(ControlConnectionString, AppControlConnectionString);
        // O2: the backup service's read-only login, set the same way.
        var backupPassword = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        BackupClientTemplate = new NpgsqlConnectionStringBuilder(ClientTemplate)
            { Username = DatabaseLogins.BackupRole, Password = backupPassword, Pooling = false }.ConnectionString; // CONNECTION LIMIT 3: no idle pool
        await DatabaseLogins.EnsureBackupLoginAsync(ControlConnectionString, backupPassword, AppControlConnectionString);

        // Starting the host runs Program.cs: the startup check (no clients yet).
        App = new CaratFlowApp(AppControlConnectionString, AppClientTemplate);
        _ = App.Server;

        ClientA = await ProvisionClientAsync("CLA");
        ClientB = await ProvisionClientAsync("CLB");
        ClientC = await ProvisionClientAsync("CLC");
    }

    /// <summary>The same objects the CLI builds, pointed at the test container.</summary>
    public (ControlDb Control, DbConnectionFactory Factory, ClientMigrationRunner Runner) CreateServices()
    {
        var control = new ControlDb(ControlConnectionString);
        var factory = new DbConnectionFactory(ClientTemplate);
        return (control, factory, new ClientMigrationRunner(control, factory, TimeProvider.System));
    }

    public NpgsqlConnection OpenClient(string dbName) =>
        new(new DbConnectionFactory(ClientTemplate).ConnectionStringFor(dbName));

    public async Task DisposeAsync()
    {
        await App.DisposeAsync();
        await _container.DisposeAsync();
    }

    public NpgsqlConnection OpenControl() => new(ControlConnectionString);

    /// <summary>A second API host on the same databases whose clock the test controls. Dispose it in the test.</summary>
    public CaratFlowApp CreateClockedApp(TimeProvider clock) => new(AppControlConnectionString, AppClientTemplate, time: clock);

    /// <summary>A connection to a client DB as the API's login (caratflow_app).</summary>
    public NpgsqlConnection OpenAppClient(TestClient client) =>
        new(new DbConnectionFactory(AppClientTemplate).ConnectionStringFor(client.DbName));

    /// <summary>
    /// A throwaway user + login with <paramref name="role"/> (password <see cref="Password"/>), for tests that
    /// disable, demote or lock out a user without disturbing the shared logins. Returns the login name, which
    /// is also the user id.
    /// </summary>
    public async Task<string> CreateLoginAsync(TestClient client, string role)
    {
        var login = $"t{Guid.NewGuid().ToString("N")[..12]}";
        await using (var conn = OpenClient(client))
        {
            await conn.ExecuteAsync("""
                INSERT INTO core.users (id, branch_id, username, full_name, role) VALUES (@U, @B, @U, 'Throwaway', @R)
                """, new { U = login, B = client.HomeBranchId, R = role });
        }
        await using (var conn = OpenControl())
        {
            await conn.ExecuteAsync("""
                INSERT INTO control.client_login (client_id, login_name, user_id, password_hash) VALUES (@C, @L, @L, @H)
                """, new { C = client.Id, L = login, H = LoginService.HashPassword(Password) });
        }
        return login;
    }

    /// <summary>An obviously fake GSTIN that passes the format rule, in <paramref name="state"/> (null: none).</summary>
    public static string? FakeGstin(string? state) => state is null ? null : $"{state}AAAAA0000A1Z5";

    public NpgsqlConnection OpenClient(TestClient client) =>
        new(new DbConnectionFactory(ClientTemplate).ConnectionStringFor(client.DbName));

    /// <summary>
    /// Real provisioning (<see cref="ClientProvisioner"/>, as <c>client create</c> runs it), then test extras:
    /// a second branch, a cashier and a manager, and a <c>cashier</c> login.
    /// </summary>
    public async Task<TestClient> ProvisionClientAsync(string code)
    {
        var (control, factory, runner) = CreateServices();
        await using var _ = control;
        await using var __ = factory;
        var created = await new ClientProvisioner(control, factory, runner)
            .CreateAsync(new CreateClientRequest(code, $"Client {code}", "owner", Password, "24"));
        if (!created.Migration.Ok) throw new InvalidOperationException(created.Migration.Error);

        var clientId = created.ClientId;
        var dbName = created.DbName;
        var connectionString = factory.ConnectionStringFor(dbName);

        var userId = $"{code.ToLowerInvariant()}-cashier";
        var secondUserId = $"{code.ToLowerInvariant()}-manager";
        long homeBranch, otherBranch;

        await using (var conn = new NpgsqlConnection(connectionString))
        {
            // Complete shop details (D18): a branch without them can't post. The GSTIN is obviously fake but passes the format rule.
            homeBranch = await conn.ExecuteScalarAsync<long>("""
                UPDATE core.branches SET legal_name = 'Main Showroom Jewellers Pvt Ltd', address = '1 Test Bazaar', city = 'Ahmedabad',
                       pincode = '380001', gstin = @Gstin
                WHERE code = 'MAIN' RETURNING id
                """, new { Gstin = FakeGstin("24") });
            otherBranch = await conn.ExecuteScalarAsync<long>("""
                INSERT INTO core.branches (code, name, legal_name, address, city, pincode, gstin, state_code)
                VALUES ('BR2', 'Second Branch', 'Second Branch Jewellers Pvt Ltd', '2 Test Bazaar', 'Ahmedabad', '380002', @Gstin, '24')
                RETURNING id
                """, new { Gstin = FakeGstin("24") });
            await conn.ExecuteAsync("""
                INSERT INTO core.users (id, branch_id, username, full_name, role)
                VALUES (@U1, @B, @U1, 'Test Cashier', 'CASHIER'),
                       (@U2, @B, @U2, 'Test Manager', 'MANAGER')
                """, new { U1 = userId, U2 = secondUserId, B = homeBranch });
            // One more user per remaining role; 'STAFF' is the column default, i.e. an unknown role (read-only).
            foreach (var (login, role) in RoleLogins.Extra)
            {
                await conn.ExecuteAsync("""
                    INSERT INTO core.users (id, branch_id, username, full_name, role) VALUES (@U, @B, @U, @N, @R)
                    """, new { U = $"{code.ToLowerInvariant()}-{login}", B = homeBranch, N = $"Test {role}", R = role });
            }
        }

        await using (var conn = OpenControl())
        {
            var hash = LoginService.HashPassword(Password);
            await conn.ExecuteAsync("""
                INSERT INTO control.client_login (client_id, login_name, user_id, password_hash)
                VALUES (@ClientId, 'cashier', @UserId, @Hash),
                       (@ClientId, 'manager', @ManagerId, @Hash)
                """, new { ClientId = clientId, UserId = userId, ManagerId = secondUserId, Hash = hash });
            foreach (var (login, _) in RoleLogins.Extra)
            {
                await conn.ExecuteAsync("""
                    INSERT INTO control.client_login (client_id, login_name, user_id, password_hash) VALUES (@C, @L, @U, @H)
                    """, new { C = clientId, L = login, U = $"{code.ToLowerInvariant()}-{login}", H = hash });
            }
        }

        return new TestClient(clientId, code, dbName, "cashier", Password, userId, secondUserId, homeBranch, otherBranch);
    }
}

/// <summary>
/// Login name per role in every test client (password <see cref="PostgresFixture.Password"/>):
/// owner (OWNER, provisioned), admin, manager, cashier, auditor, staff (unknown role).
/// </summary>
public static class RoleLogins
{
    public const string Owner = "owner";
    public const string Admin = "admin";
    public const string Manager = "manager";
    public const string Cashier = "cashier";
    public const string Auditor = "auditor";
    public const string Staff = "staff";

    /// <summary>Users added on top of the provisioned owner and the fixture's cashier and manager.</summary>
    internal static readonly (string Login, string Role)[] Extra = [(Admin, "ADMIN"), (Auditor, "AUDITOR"), (Staff, "STAFF")];
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "database";
}
