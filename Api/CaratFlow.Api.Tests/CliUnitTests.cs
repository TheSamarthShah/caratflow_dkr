using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Core.Clients;
using CaratFlow.Api.Core.Clients.Cli;

namespace CaratFlow.Api.Tests;

/// <summary>No database: argument parsing, the result table, and the script names in the journal.</summary>
public sealed class CliUnitTests
{
    [Theory]
    [InlineData(new[] { "migrate" }, true)] // still the CLI: it then fails parsing with exit 2, never starts the web API
    [InlineData(new[] { "migrate", "control" }, true)]
    [InlineData(new[] { "client", "create" }, true)]
    [InlineData(new[] { "user", "reset-password" }, true)]
    [InlineData(new[] { "--urls", "http://x" }, false)]
    [InlineData(new string[0], false)]
    public void Only_migrate_and_client_start_the_cli(string[] args, bool expected) =>
        Assert.Equal(expected, CliArgs.IsCliInvocation(args));

    [Fact]
    public void Parses_options_in_both_forms_and_flags()
    {
        var cmd = CliArgs.Parse(["client", "create", "--code", "ABC", "--name=Shree Jewellers", "--owner-login", "ram", "--state-code", "24", "--owner-password-stdin"]);

        Assert.Equal(CliArgs.ClientCreate, cmd.Name);
        Assert.Equal("ABC", cmd.Option("--code"));
        Assert.Equal("Shree Jewellers", cmd.Option("--name"));
        Assert.Equal("ram", cmd.Option("--owner-login"));
        Assert.True(cmd.Has("--owner-password-stdin"));
    }

    [Fact]
    public void Client_option_is_optional()
    {
        Assert.Null(CliArgs.Parse(["migrate", "clients"]).Option("--client"));
        Assert.Equal("X", CliArgs.Parse(["migrate", "clients", "--client", "X"]).Option("--client"));
    }

    [Theory]
    [InlineData("migrate")]                                         // missing sub-command
    [InlineData("migrate", "everything")]                           // unknown command
    [InlineData("migrate", "clients", "--client")]                  // option without value
    [InlineData("migrate", "clients", "--client", "A", "--client", "B")] // duplicate
    [InlineData("migrate", "clients", "--force")]                   // unknown option
    [InlineData("migrate", "clients", "stray")]                     // positional
    [InlineData("migrate", "control", "--client", "A")]             // option of another command
    [InlineData("client", "create", "--code", "A", "--name", "B")]  // missing --owner-login
    [InlineData("client", "create", "--code", "A", "--name", "B", "--owner-login", "c", "--state-code", "24", "--owner-password-stdin=x")]
    [InlineData("client", "create", "--code", "A", "--name", "B", "--owner-login", "c", "--state-code", "24", "--owner-password", "secret")] // never on the command line
    [InlineData("client", "create", "--code", "A", "--name", "B", "--owner-login", "c")] // missing --state-code
    [InlineData("client", "set-branch-state", "--client", "A", "--state-code", "24")]   // missing --branch
    [InlineData("user", "reset-password", "--client", "A")]                // missing --login
    [InlineData("user", "reset-password", "--client", "A", "--login", "b", "--password", "x")] // never a password on the command line
    public void Rejects_bad_command_lines(params string[] args)
    {
        Assert.Throws<CliUsageException>(() => CliArgs.Parse(args));
    }

    [Fact]
    public void Table_aligns_columns_and_counts_failures()
    {
        var table = ResultTable.ForMigrations(
        [
            new ClientMigrationResult("A", "cf_a", true, "101_RowVersion.sql", 2, TimeSpan.FromMilliseconds(1210), null),
            new ClientMigrationResult("LONGCODE", "cf_longcode", false, "001_CreateSchemas.sql", 1, TimeSpan.Zero,
                "002_CoreTables.sql: 42P07: relation \"branches\" already exists\nmore"),
        ]);

        var lines = table.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length); // header, rule, 2 rows, summary
        Assert.StartsWith("CLIENT    DATABASE     STATUS", lines[0]);
        Assert.StartsWith("A         cf_a         OK      101_RowVersion.sql     2    1.2s", lines[2]);
        Assert.Contains("FAILED", lines[3]);
        Assert.Contains("already exists more", lines[3]); // error flattened to one line
        Assert.Equal("2 client(s): 1 OK, 1 failed.", lines[4]);
        Assert.All(lines, l => Assert.False(l.EndsWith(' ')));
    }

    /// <summary>
    /// The scripts moved to Database/Client/, but DbUp's journal in every existing client database
    /// stores the OLD resource names. If these change, every client re-runs its applied scripts.
    /// </summary>
    [Fact]
    public void Client_scripts_keep_their_journaled_names()
    {
        var names = typeof(DatabaseMigrator).Assembly.GetManifestResourceNames();

        Assert.Contains("CaratFlow.Api.Database.Scripts.001_CreateSchemas.sql", names);
        Assert.Contains("CaratFlow.Api.Database.Scripts.002_CoreTables.sql", names);
        Assert.Contains("CaratFlow.Api.Database.Scripts.100_AuditTriggerSetup.sql", names);
        Assert.Contains("CaratFlow.Api.Database.Seed.001_SeedCoreData.sql", names);
        Assert.DoesNotContain(names, n => n.Contains(".Database.Client.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("abc", "cf_abc")]
    [InlineData("SHREE_01", "cf_shree_01")]
    public void Database_name_comes_from_the_code(string code, string expected) =>
        Assert.Equal(expected, ClientProvisioner.DbNameFor(code));
}
