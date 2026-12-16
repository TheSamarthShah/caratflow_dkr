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

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public string ControlConnectionString { get; private set; } = "";

    /// <summary>Host + credentials, no database: the same shape as ConnectionStrings:ClientTemplate.</summary>
    public string ClientTemplate { get; private set; } = "";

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

        // Starting the host runs Program.cs: control DB migration (no clients yet).
        App = new CaratFlowApp(ControlConnectionString, ClientTemplate);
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

    /// <summary>Users + logins for admin, auditor and staff; a login for the existing manager user.</summary>
    private async Task AddRoleLoginsAsync(long clientId, string connectionString, long homeBranch, string code, string managerUserId)
    {
        var prefix = code.ToLowerInvariant();
        (string Login, string Role)[] extra = [(RoleLogins.Admin, "ADMIN"), (RoleLogins.Auditor, "AUDITOR"), (RoleLogins.Staff, "STAFF")];
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            foreach (var (login, role) in extra)
            {
                await conn.ExecuteAsync("""
                    INSERT INTO core.users (id, branch_id, username, full_name, role) VALUES (@Id, @B, @Id, @Name, @Role)
                    """, new { Id = $"{prefix}-{login}", B = homeBranch, Name = $"Test {role}", Role = role });
            }
        }

        var hash = LoginService.HashPassword(Password);
        await using var control = OpenControl();
        foreach (var (login, userId) in extra.Select(e => (Login: e.Login, UserId: $"{prefix}-{e.Login}")).Append((Login: RoleLogins.Manager, UserId: managerUserId)))
        {
            await control.ExecuteAsync("""
                INSERT INTO control.client_login (client_id, login_name, user_id, password_hash) VALUES (@C, @L, @U, @H)
                """, new { C = clientId, L = login, U = userId, H = hash });
        }
    }

    public NpgsqlConnection OpenClient(TestClient client) =>
        new(new DbConnectionFactory(ClientTemplate).ConnectionStringFor(client.DbName));

    /// <summary>
    /// Real provisioning (<see cref="ClientProvisioner"/>, as <c>client create</c> runs it), then test extras:
    /// a second branch, a cashier and a manager, and a <c>cashier</c> login. Plus one login per role for the
    /// D14 tests, named after the role in lower case (<see cref="RoleLogins"/>), all with <see cref="Password"/>.
    /// </summary>
    private async Task<TestClient> ProvisionClientAsync(string code)
    {
        var (control, factory, runner) = CreateServices();
        await using var _ = control;
        await using var __ = factory;
        var created = await new ClientProvisioner(control, factory, runner)
            .CreateAsync(new CreateClientRequest(code, $"Client {code}", "owner", Password));
        if (!created.Migration.Ok) throw new InvalidOperationException(created.Migration.Error);

        var clientId = created.ClientId;
        var dbName = created.DbName;
        var connectionString = factory.ConnectionStringFor(dbName);

        var userId = $"{code.ToLowerInvariant()}-cashier";
        var secondUserId = $"{code.ToLowerInvariant()}-manager";
        long homeBranch, otherBranch;

        await using (var conn = new NpgsqlConnection(connectionString))
        {
            homeBranch = await conn.ExecuteScalarAsync<long>("SELECT id FROM core.branches WHERE code = 'MAIN'");
            otherBranch = await conn.ExecuteScalarAsync<long>("""
                INSERT INTO core.branches (code, name, state_code) VALUES ('BR2', 'Second Branch', '24')
                RETURNING id
                """);
            await conn.ExecuteAsync("""
                INSERT INTO core.users (id, branch_id, username, full_name, role)
                VALUES (@U1, @B, @U1, 'Test Cashier', 'CASHIER'),
                       (@U2, @B, @U2, 'Test Manager', 'MANAGER')
                """, new { U1 = userId, U2 = secondUserId, B = homeBranch });
        }

        await using (var conn = OpenControl())
        {
            await conn.ExecuteAsync("""
                INSERT INTO control.client_login (client_id, login_name, user_id, password_hash)
                VALUES (@ClientId, 'cashier', @UserId, @Hash)
                """, new { ClientId = clientId, UserId = userId, Hash = LoginService.HashPassword(Password) });
        }

        await AddRoleLoginsAsync(clientId, connectionString, homeBranch, code, secondUserId);

        return new TestClient(clientId, code, dbName, "cashier", Password, userId, secondUserId, homeBranch, otherBranch);
    }
}

/// <summary>Logins the fixture adds to every client: login name → role. "owner" and "cashier" exist already.</summary>
public static class RoleLogins
{
    public const string Owner = "owner";
    public const string Admin = "admin";
    public const string Manager = "manager";
    public const string Cashier = "cashier";
    public const string Auditor = "auditor";
    /// <summary>Role 'STAFF': the column default, unknown to the permission table → read-only.</summary>
    public const string Staff = "staff";
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "database";
}
