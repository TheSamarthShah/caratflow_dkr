using System.Net;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Core.Clients.Cli;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;

namespace CaratFlow.Api.Tests;

/// <summary>
/// The admin CLI end to end against the test container: <c>client create</c>, <c>migrate clients</c>,
/// and the schema version it records in the control database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ClientMigrationTests(PostgresFixture db)
{
    private const string OwnerPassword = "Owner@12345";

    /// <summary>The newest run-once client script, i.e. what a fully migrated client's schema_version must be.</summary>
    private static readonly string LatestClientScript = typeof(DatabaseMigrator).Assembly.GetManifestResourceNames()
        .Where(n => n.Contains(DatabaseMigrator.ClientScriptsPrefix, StringComparison.Ordinal))
        .Select(n => n[(n.IndexOf(DatabaseMigrator.ClientScriptsPrefix, StringComparison.Ordinal) + DatabaseMigrator.ClientScriptsPrefix.Length)..])
        .Order(StringComparer.Ordinal)
        .Last();

    private sealed record ClientRow(string Code, string? SchemaVersion, DateTimeOffset? MigratedAt, string? LastMigrationStatus, string? LastMigrationError);

    [Fact]
    public async Task Create_two_clients_then_migrate_both()
    {
        var createA = await RunCliAsync(["client", "create", "--code", "MGA", "--name", "Migrate A", "--owner-login", "Owner", "--owner-password-stdin"], OwnerPassword);
        var createB = await RunCliAsync(["client", "create", "--code=mgb", "--name=Migrate B", "--owner-login=owner", "--owner-password-stdin"], OwnerPassword);
        Assert.True(createA.Exit == CaratFlowCli.ExitOk, createA.Out + createA.Error);
        Assert.True(createB.Exit == CaratFlowCli.ExitOk, createB.Out + createB.Error);

        // The owner can log in to the new client straight away (login name was lower-cased).
        var http = db.App.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await http.PostLoginAsync("MGA", "owner", OwnerPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.PostLoginAsync("MGB", "owner", OwnerPassword)).StatusCode);

        var migrate = await RunCliAsync(["migrate", "clients"]);

        Assert.True(migrate.Exit == CaratFlowCli.ExitOk, migrate.Out + migrate.Error);
        Assert.Matches(@"MGA\s+cf_mga\s+OK", migrate.Out);
        Assert.Matches(@"MGB\s+cf_mgb\s+OK", migrate.Out);
        foreach (var code in new[] { "MGA", "MGB" })
        {
            var row = await ReadClientAsync(code);
            Assert.Equal(LatestClientScript, row.SchemaVersion);
            Assert.Equal("OK", row.LastMigrationStatus);
            Assert.Null(row.LastMigrationError);
            Assert.NotNull(row.MigratedAt);
        }

        // Running create again finishes nothing new and never resets the owner's password.
        var again = await RunCliAsync(["client", "create", "--code", "MGA", "--name", "Migrate A", "--owner-login", "owner", "--owner-password-stdin"], "Different@123");
        Assert.Equal(CaratFlowCli.ExitOk, again.Exit);
        Assert.Contains("already existed", again.Out);
        Assert.Equal(HttpStatusCode.OK, (await http.PostLoginAsync("MGA", "owner", OwnerPassword)).StatusCode);
    }

    [Fact]
    public async Task Failing_client_does_not_stop_the_others_and_is_reported()
    {
        // MGX: a database where 002_CoreTables.sql will fail (core.branches already exists).
        // MGY: an empty database registered after MGX, so it is migrated AFTER the failure.
        await CreateDatabaseAsync("cf_mgx");
        await CreateDatabaseAsync("cf_mgy");
        await using (var conn = db.OpenClient("cf_mgx"))
        {
            await conn.ExecuteAsync("CREATE SCHEMA core; CREATE TABLE core.branches (id INT)");
        }
        await using (var conn = db.OpenControl())
        {
            await conn.ExecuteAsync("""
                INSERT INTO control.client (code, name, db_name) VALUES ('MGX', 'Broken', 'cf_mgx');
                INSERT INTO control.client (code, name, db_name) VALUES ('MGY', 'Fresh', 'cf_mgy');
                """);
        }

        try
        {
            var migrate = await RunCliAsync(["migrate", "clients"]);

            Assert.Equal(CaratFlowCli.ExitFailed, migrate.Exit);
            Assert.Matches(@"MGX\s+cf_mgx\s+FAILED\s+001_CreateSchemas\.sql\s+.*002_CoreTables\.sql", migrate.Out);
            Assert.Matches(@"MGY\s+cf_mgy\s+OK\s+" + LatestClientScript.Replace(".", @"\."), migrate.Out);
            Assert.Matches(@"CLA\s+cf_cla\s+OK", migrate.Out); // the healthy clients too
            Assert.Contains("1 failed", migrate.Out);

            var broken = await ReadClientAsync("MGX");
            Assert.Equal("FAILED", broken.LastMigrationStatus);
            Assert.Equal("001_CreateSchemas.sql", broken.SchemaVersion); // last script that DID apply
            Assert.Contains("branches", broken.LastMigrationError);

            var fresh = await ReadClientAsync("MGY");
            Assert.Equal("OK", fresh.LastMigrationStatus);
            Assert.Equal(LatestClientScript, fresh.SchemaVersion);
            await using var freshConn = db.OpenClient("cf_mgy");
            Assert.True(await freshConn.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM core.branches WHERE is_default)"));
        }
        finally
        {
            // Other tests in this collection run `migrate clients` and expect every client to be healthy.
            await using var conn = db.OpenControl();
            await conn.ExecuteAsync("DELETE FROM control.client WHERE code IN ('MGX', 'MGY')");
        }
    }

    [Fact]
    public async Task Client_option_migrates_only_that_client()
    {
        var one = await RunCliAsync(["migrate", "clients", "--client", "cla"]);

        Assert.Equal(CaratFlowCli.ExitOk, one.Exit);
        Assert.Matches(@"CLA\s+cf_cla\s+OK", one.Out);
        Assert.DoesNotContain("CLB", one.Out);
        Assert.Contains("1 client(s)", one.Out);
    }

    [Fact]
    public async Task Unknown_client_is_a_usage_error()
    {
        var result = await RunCliAsync(["migrate", "clients", "--client", "NOPE"]);

        Assert.Equal(CaratFlowCli.ExitUsage, result.Exit);
        Assert.Contains("Unknown client 'NOPE'", result.Error);
    }

    [Theory]
    [InlineData("1BAD")]   // must start with a letter
    [InlineData("A")]      // too short
    [InlineData("AB;CD")]  // not an identifier character
    public async Task Create_rejects_bad_codes_before_touching_anything(string code)
    {
        var result = await RunCliAsync(["client", "create", "--code", code, "--name", "X", "--owner-login", "owner", "--owner-password-stdin"], OwnerPassword);

        Assert.Equal(CaratFlowCli.ExitUsage, result.Exit);
        await using var conn = db.OpenControl();
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM control.client WHERE code = upper(@Code)", new { Code = code }));
    }

    [Fact]
    public async Task Create_rejects_a_short_password()
    {
        var result = await RunCliAsync(["client", "create", "--code", "MGS", "--name", "Short", "--owner-login", "owner", "--owner-password-stdin"], "short");

        Assert.Equal(CaratFlowCli.ExitUsage, result.Exit);
        Assert.Contains("at least", result.Error);
    }

    private async Task<(int Exit, string Out, string Error)> RunCliAsync(string[] args, string? stdin = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var context = new CliContext(
            db.ControlConnectionString, db.ClientTemplate, output, error, new StringReader(stdin ?? ""), TimeProvider.System);
        var exit = await CaratFlowCli.RunAsync(args, context);
        return (exit, output.ToString(), error.ToString());
    }

    private async Task<ClientRow> ReadClientAsync(string code)
    {
        await using var conn = db.OpenControl();
        return await conn.QuerySingleAsync<ClientRow>("""
            SELECT code, schema_version, migrated_at, last_migration_status, last_migration_error
            FROM control.client WHERE code = @Code
            """, new { Code = code });
    }

    private async Task CreateDatabaseAsync(string name)
    {
        await using var conn = db.OpenControl();
        // Test-only fixed names; CREATE DATABASE cannot take a parameter.
        await conn.ExecuteAsync($"DROP DATABASE IF EXISTS {name}; CREATE DATABASE {name}");
    }
}
