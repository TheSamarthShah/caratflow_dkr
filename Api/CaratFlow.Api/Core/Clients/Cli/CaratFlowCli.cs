using CaratFlow.Api.Cash;
using System.Globalization;
using System.Security.Cryptography;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.OldGold;
using CaratFlow.Api.Sales.Estimates;
using Dapper;

namespace CaratFlow.Api.Core.Clients.Cli;

/// <summary>Everything a command needs from outside; tests pass their own.</summary>
/// <param name="ControlConnectionString">The OWNER login's control DB (ConnectionStrings:ControlOwner, D17).</param>
/// <param name="ClientTemplate">The OWNER login's client template (ConnectionStrings:ClientTemplateOwner).</param>
/// <param name="AppControlConnectionString">The API's login (ConnectionStrings:Control). Set: every migration of
/// the control DB also gives caratflow_app LOGIN with this string's password.</param>
/// <param name="BackupPassword">O2: BACKUP_DB_PASSWORD. Set: every migration of the control DB also gives
/// caratflow_backup LOGIN with it.</param>
public sealed record CliContext(
    string ControlConnectionString,
    string ClientTemplate,
    TextWriter Out,
    TextWriter Error,
    TextReader In,
    TimeProvider Clock,
    string? AppControlConnectionString = null,
    string? BackupPassword = null);

/// <summary>
/// Admin commands run by the same executable as the API (<c>dotnet CaratFlow.Api.dll migrate clients</c>),
/// so they ship in the same image with the same embedded scripts and configuration. See <see cref="CliArgs.Usage"/>.
/// <para>
/// <c>migrate clients</c> and <c>client create</c> migrate the control database first: they write
/// schema versions there, so it must be current. That is idempotent and cheap.
/// </para>
/// </summary>
public static class CaratFlowCli
{
    public const int ExitOk = 0;
    public const int ExitFailed = 1;
    public const int ExitUsage = 2;

    /// <summary>Entry point from Program.cs: same configuration sources as the web API.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        // A bad command line is reported before configuration is even read.
        if (await TryParseAsync(args, Console.Error) is null) return ExitUsage;

        // A web builder only to read configuration exactly as the API does (appsettings.{Environment}.json,
        // environment variables, ASPNETCORE_ENVIRONMENT). It is never built or run, so no server starts.
        // Args = [] keeps "--client X" from also becoming configuration keys.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        // D17: commands run as the OWNER login (they create databases, run DDL, write control.client).
        var control = builder.Configuration.GetConnectionString("ControlOwner");
        var template = builder.Configuration.GetConnectionString("ClientTemplateOwner");
        var appControl = builder.Configuration.GetConnectionString("Control");
        if (string.IsNullOrWhiteSpace(control) || string.IsNullOrWhiteSpace(template))
        {
            await Console.Error.WriteLineAsync("ConnectionStrings:ControlOwner and ConnectionStrings:ClientTemplateOwner (the owner login) are required.");
            return ExitUsage;
        }

        string? backupPassword = null;
        if (builder.Configuration["Database:BackupPasswordFile"] is { Length: > 0 } backupFile)
        {
            if (ReadSecretFile(backupFile) is not { } read)
            {
                await Console.Error.WriteLineAsync(
                    "BACKUP_DB_PASSWORD is empty or missing in .env (Database:BackupPasswordFile has no value). The backup service needs it. See .env.example.");
                return ExitUsage;
            }
            backupPassword = read;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        return await RunAsync(args, new CliContext(control, template, Console.Out, Console.Error, Console.In, TimeProvider.System,
            string.IsNullOrWhiteSpace(appControl) ? null : appControl, backupPassword), cts.Token);
    }

    /// <summary>
    /// A docker compose secret (<c>secrets: name: environment: VAR</c>): the value of VAR as a file under /run/secrets, so
    /// it never shows in <c>docker inspect</c>. An EMPTY variable gives no file at all: null, like an empty file.
    /// A line break at the end (a file written by hand) is not part of the password.
    /// </summary>
    internal static string? ReadSecretFile(string path)
    {
        if (!File.Exists(path)) return null;
        var value = File.ReadAllText(path).TrimEnd('\r', '\n');
        return value.Length == 0 ? null : value;
    }

    public static async Task<int> RunAsync(string[] args, CliContext ctx, CancellationToken ct = default)
    {
        if (await TryParseAsync(args, ctx.Error) is not { } command) return ExitUsage;

        await using var controlDb = new ControlDb(ctx.ControlConnectionString);
        await using var factory = new DbConnectionFactory(ctx.ClientTemplate);
        var runner = new ClientMigrationRunner(controlDb, factory, ctx.Clock);

        try
        {
            return command.Name switch
            {
                CliArgs.MigrateControl => await MigrateControlCommandAsync(ctx, ct),
                CliArgs.MigrateClients => await MigrateClientsAsync(command, ctx, runner, ct),
                CliArgs.ClientCreate => await CreateClientAsync(command, ctx, controlDb, factory, runner, ct),
                CliArgs.ClientSetBranchState => await SetBranchStateAsync(command, ctx, factory, runner, ct),
                CliArgs.ClientSetEstimateDays => await SetEstimateDaysAsync(command, ctx, factory, runner, ct),
                CliArgs.ClientSetCashLimit => await SetLimitAsync(command, ctx, factory, runner, CashSettings.DifferenceLimitKey, CashSettings.MaxLimit,
                    "Largest cash difference (₹) a day may close with, without a reason (D21)", "a cash difference", ct),
                CliArgs.ClientSetOldGoldLimit => await SetLimitAsync(command, ctx, factory, runner, OldGoldSettings.DifferenceLimitKey, OldGoldSettings.MaxLimit,
                    "Largest difference (₹) between a bill's old gold and its second weighing without a reason (D22)", "an old gold difference", ct),
                CliArgs.UserResetPassword => await ResetPasswordAsync(command, ctx, controlDb, factory, ct),
                _ => ExitUsage,
            };
        }
        catch (ArgumentException ex)
        {
            await ctx.Error.WriteLineAsync(ex.Message);
            return ExitUsage;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await ctx.Error.WriteLineAsync($"FAILED: {ex.Message}{(ex.InnerException is null ? "" : " " + ex.InnerException.Message)}");
            return ExitFailed;
        }
    }

    private static async Task<CliCommand?> TryParseAsync(string[] args, TextWriter error)
    {
        try
        {
            return CliArgs.Parse(args);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message);
            await error.WriteLineAsync(CliArgs.Usage);
            return null;
        }
    }

    private static async Task<int> MigrateControlCommandAsync(CliContext ctx, CancellationToken ct)
    {
        await MigrateControlAsync(ctx, ct);
        await ctx.Out.WriteLineAsync("Control database is up to date.");
        return ExitOk;
    }

    /// <summary>
    /// Control scripts and seeds, then (D17) caratflow_app's LOGIN + password from ConnectionStrings:Control.
    /// Scripts first: they create the role. The password itself is never printed.
    /// </summary>
    private static async Task MigrateControlAsync(CliContext ctx, CancellationToken ct)
    {
        DatabaseMigrator.MigrateControl(ctx.ControlConnectionString);
        if (ctx.AppControlConnectionString is { } app)
        {
            await DatabaseLogins.EnsureAppLoginAsync(ctx.ControlConnectionString, app, ct);
            await ctx.Out.WriteLineAsync($"Login {DatabaseLogins.AppRole}: password set from ConnectionStrings:Control.");
        }
        if (ctx.BackupPassword is { } backup)
        {
            await DatabaseLogins.EnsureBackupLoginAsync(ctx.ControlConnectionString, backup, ctx.AppControlConnectionString, ct);
            await ctx.Out.WriteLineAsync($"Login {DatabaseLogins.BackupRole}: password set from BACKUP_DB_PASSWORD.");
        }
    }

    private static async Task<int> MigrateClientsAsync(
        CliCommand command, CliContext ctx, ClientMigrationRunner runner, CancellationToken ct)
    {
        await MigrateControlAsync(ctx, ct);

        var code = command.Option("--client");
        var clients = await runner.ListClientsAsync(code, ct);
        if (code is not null && clients.Count == 0)
        {
            await ctx.Error.WriteLineAsync($"Unknown client '{code}'.");
            return ExitUsage;
        }
        if (clients.Count == 0)
        {
            await ctx.Out.WriteLineAsync("No clients.");
            return ExitOk;
        }

        var results = await runner.MigrateAsync(clients, ct);
        await ctx.Out.WriteAsync(ResultTable.ForMigrations(results));
        return results.All(r => r.Ok) ? ExitOk : ExitFailed;
    }

    private static async Task<int> CreateClientAsync(
        CliCommand command, CliContext ctx, ControlDb controlDb, IDbConnectionFactory factory,
        ClientMigrationRunner runner, CancellationToken ct)
    {
        // The password never comes from an argument: arguments show up in the process list and shell history.
        var generated = !command.Has("--owner-password-stdin");
        var password = generated ? GeneratePassword() : (await ctx.In.ReadLineAsync(ct))?.Trim() ?? "";

        var request = ClientProvisioner.Normalize(new CreateClientRequest(
            command.Option("--code")!, command.Option("--name")!, command.Option("--owner-login")!, password, command.Option("--state-code")!));

        await MigrateControlAsync(ctx, ct);

        var result = await new ClientProvisioner(controlDb, factory, runner).CreateAsync(request, ct);
        await ctx.Out.WriteAsync(ResultTable.ForMigrations([result.Migration]));

        if (!result.Migration.Ok)
        {
            await ctx.Error.WriteLineAsync($"Client {result.Code} NOT created: migration failed. Fix it and run the same command again.");
            return ExitFailed;
        }

        await ctx.Out.WriteLineAsync($"Client {result.Code} (id {result.ClientId}) is ready in database {result.DbName}.");
        await ctx.Out.WriteLineAsync(result.StateSet
            ? $"Branch {ClientProvisioner.MainBranch}: GST state {request.StateCode}."
            : $"The client already existed; its branch state was not changed. To change it: client set-branch-state --client {result.Code} --branch {ClientProvisioner.MainBranch} --state-code NN");
        if (!result.LoginCreated)
            await ctx.Out.WriteLineAsync($"Owner login '{request.OwnerLogin}' already existed; its password was not changed.");
        else if (generated)
            await ctx.Out.WriteLineAsync($"Owner login '{request.OwnerLogin}', password (shown once): {password}");
        else
            await ctx.Out.WriteLineAsync($"Owner login '{request.OwnerLogin}' created.");
        return ExitOk;
    }

    private sealed record BranchRow(long Id, string Name, string? StateCode, string? Gstin);

    /// <summary>
    /// Corrects a branch's GST state. Refused once the branch has posted a bill (POSTED or VOID): those bills were taxed for
    /// the old state. Refused while it has held drafts too: a walk-in's draft stores the BRANCH's state as the customer's,
    /// so after 24 → 27 it would look like a customer from another state and be charged IGST.
    /// <para>
    /// FOR UPDATE before looking for bills: a post holds this row FOR SHARE until it commits, so we wait for it and then
    /// see its bill. A post that comes later waits for us and uses the new state.
    /// </para>
    /// </summary>
    private static async Task<int> SetBranchStateAsync(
        CliCommand command, CliContext ctx, IDbConnectionFactory factory, ClientMigrationRunner runner, CancellationToken ct)
    {
        var state = ClientProvisioner.NormalizeState(command.Option("--state-code"));
        var clientCode = command.Option("--client")!.Trim().ToUpperInvariant();
        var branchCode = command.Option("--branch")!.Trim().ToUpperInvariant();
        if ((await runner.ListClientsAsync(clientCode, ct)).SingleOrDefault() is not { } client)
        {
            await ctx.Error.WriteLineAsync($"Unknown client '{clientCode}'.");
            return ExitUsage;
        }

        await using var conn = await factory.DataSourceFor(client.DbName).OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct); // rolls back unless committed
        var branch = await conn.QuerySingleOrDefaultAsync<BranchRow>(new CommandDefinition(
            """SELECT id AS "Id", name AS "Name", state_code AS "StateCode", gstin AS "Gstin" FROM core.branches WHERE upper(code) = @Code FOR UPDATE""",
            new { Code = branchCode }, tx, cancellationToken: ct));
        if (branch is null)
        {
            await ctx.Error.WriteLineAsync($"Client {clientCode} has no branch '{branchCode}'.");
            return ExitUsage;
        }
        if (branch.StateCode == state)
        {
            await ctx.Out.WriteLineAsync($"Branch {branchCode} ({branch.Name}) already has GST state {state}.");
            return ExitOk;
        }
        var (posted, drafts) = await conn.QuerySingleAsync<(int, int)>(new CommandDefinition("""
            SELECT count(*) FILTER (WHERE status <> 'DRAFT')::int, count(*) FILTER (WHERE status = 'DRAFT')::int
            FROM sales.invoice WHERE branch_id = @Id
            """, new { branch.Id }, tx, cancellationToken: ct));
        if (posted > 0)
        {
            await ctx.Error.WriteLineAsync($"REFUSED: branch {branchCode} has {posted} posted bill(s), taxed for state {branch.StateCode ?? "(none)"}. Its state can't change any more.");
            return ExitFailed;
        }
        if (drafts > 0)
        {
            await ctx.Error.WriteLineAsync($"REFUSED: branch {branchCode} has {drafts} held draft bill(s), priced for state {branch.StateCode ?? "(none)"}. Delete them first, then run this again.");
            return ExitFailed;
        }

        // The first two digits of a GSTIN are its state: bills would show one state's GSTIN and be taxed for another.
        if (branch.Gstin is { } gstin && Gstin.IsValid(gstin) && Gstin.ContradictsState(gstin, state))
        {
            await ctx.Error.WriteLineAsync($"REFUSED: branch {branchCode} has GSTIN {gstin}, which is registered in state {Gstin.StateOf(gstin)}, not {state}. If the GSTIN is right, use --state-code {Gstin.StateOf(gstin)}. If {state} is right, clear the GSTIN on the Branches screen, run this again, then enter the correct GSTIN.");
            return ExitFailed;
        }

        await conn.ExecuteAsync(new CommandDefinition("UPDATE core.branches SET state_code = @state WHERE id = @Id",
            new { state, branch.Id }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        await ctx.Out.WriteLineAsync($"Branch {branchCode} ({branch.Name}): GST state {branch.StateCode ?? "(none)"} -> {state}.");
        return ExitOk;
    }

    /// <summary>
    /// How many days the price of a new estimate is good for (D19), 0 to 30. The one place that checks the range; the API
    /// reads anything else as 0. Estimates already saved keep their own date.
    /// </summary>
    private static async Task<int> SetEstimateDaysAsync(
        CliCommand command, CliContext ctx, IDbConnectionFactory factory, ClientMigrationRunner runner, CancellationToken ct)
    {
        var clientCode = command.Option("--client")!.Trim().ToUpperInvariant();
        if (!int.TryParse(command.Option("--days"), NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            || days > EstimateSettings.MaxValidDays)
        {
            await ctx.Error.WriteLineAsync($"--days must be a whole number from 0 to {EstimateSettings.MaxValidDays}.");
            return ExitUsage;
        }
        if ((await runner.ListClientsAsync(clientCode, ct)).SingleOrDefault() is not { } client)
        {
            await ctx.Error.WriteLineAsync($"Unknown client '{clientCode}'.");
            return ExitUsage;
        }

        await using var conn = await factory.DataSourceFor(client.DbName).OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO core.system_settings (key, value, description) VALUES (@Key, to_jsonb(@Days), @Description)
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = NOW()
            """, new { Key = EstimateSettings.ValidDaysKey, Days = days, Description = "Days an estimate's price is good for (0 = that day only, at most 30)" },
            cancellationToken: ct));
        await ctx.Out.WriteLineAsync($"Client {clientCode}: new estimates are valid for {days} day(s) after their date.");
        return ExitOk;
    }

    /// <summary>
    /// The largest difference that needs no reason: of the cash at a closing (D21), or of a packet of old gold (D22). 0 to
    /// <paramref name="max"/> rupees, at most 2 decimals. The one place that checks the range; the API and the database read
    /// anything else as 0 (every difference needs a reason). What is already stored keeps its reason or its lack of one.
    /// </summary>
    private static async Task<int> SetLimitAsync(
        CliCommand command, CliContext ctx, IDbConnectionFactory factory, ClientMigrationRunner runner,
        string key, decimal max, string description, string what, CancellationToken ct)
    {
        var clientCode = command.Option("--client")!.Trim().ToUpperInvariant();
        if (!decimal.TryParse(command.Option("--amount"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            || amount > max || amount != Math.Round(amount, 2))
        {
            await ctx.Error.WriteLineAsync($"--amount must be a number of rupees from 0 to {max}, with at most 2 decimals.");
            return ExitUsage;
        }
        if ((await runner.ListClientsAsync(clientCode, ct)).SingleOrDefault() is not { } client)
        {
            await ctx.Error.WriteLineAsync($"Unknown client '{clientCode}'.");
            return ExitUsage;
        }

        await using var conn = await factory.DataSourceFor(client.DbName).OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO core.system_settings (key, value, description) VALUES (@Key, to_jsonb(@Amount), @Description)
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = NOW()
            """, new { Key = key, Amount = amount, Description = description }, cancellationToken: ct));
        await ctx.Out.WriteLineAsync($"Client {clientCode}: {what} above ₹{amount.ToString("0.00", CultureInfo.InvariantCulture)} needs a reason.");
        return ExitOk;
    }

    private sealed record LoginRow(long ClientId, string DbName, string UserId, bool LoginActive);

    /// <summary>
    /// The owner (or anyone) locked out: a temporary password through the same path as the API's reset
    /// (<see cref="PasswordWriter"/>): sessions revoked, older access tokens refused, change forced at sign-in.
    /// It does not re-activate a disabled login or user: it says so, and that stays a deliberate, separate step.
    /// </summary>
    private static async Task<int> ResetPasswordAsync(
        CliCommand command, CliContext ctx, ControlDb controlDb, IDbConnectionFactory factory, CancellationToken ct)
    {
        await MigrateControlAsync(ctx, ct);

        var code = command.Option("--client")!.Trim().ToUpperInvariant();
        var login = command.Option("--login")!.Trim().ToLowerInvariant();
        LoginRow? row;
        await using (var conn = await controlDb.OpenAsync(ct))
        {
            row = await conn.QuerySingleOrDefaultAsync<LoginRow>(new CommandDefinition("""
                SELECT c.id AS client_id, c.db_name, l.user_id, l.is_active AS login_active
                FROM control.client c JOIN control.client_login l ON l.client_id = c.id
                WHERE c.code = @Code AND l.login_name = @Login
                """, new { Code = code, Login = login }, cancellationToken: ct));
        }
        if (row is null)
        {
            await ctx.Error.WriteLineAsync($"No login '{login}' for client '{code}'.");
            return ExitUsage;
        }

        bool userActive;
        await using (var conn = await factory.DataSourceFor(row.DbName).OpenConnectionAsync(ct))
        {
            userActive = await conn.ExecuteScalarAsync<bool?>(new CommandDefinition(
                "SELECT is_active FROM core.users WHERE id = @Id", new { Id = row.UserId }, cancellationToken: ct)) ?? false;
        }

        var temporary = PasswordPolicy.GenerateTemporary();
        await PasswordWriter.WriteAsync(controlDb, factory, ctx.Clock, row.ClientId, row.DbName, row.UserId,
            temporary, mustChange: true, actor: null, ct);

        await ctx.Out.WriteLineAsync($"Login '{login}' of client {code}: temporary password (shown once): {temporary}");
        await ctx.Out.WriteLineAsync("It must be changed at the next sign-in. Every session of this login was ended.");
        if (!row.LoginActive) await ctx.Out.WriteLineAsync("WARNING: this login is disabled (control.client_login.is_active): it still can't sign in.");
        if (!userActive) await ctx.Out.WriteLineAsync("WARNING: this user is inactive (core.users.is_active): it still can't sign in.");
        return ExitOk;
    }

    /// <summary>
    /// RandomNumberGenerator.GetString (.NET 8+) picks each character with a cryptographic RNG and no
    /// modulo bias. The alphabet leaves out look-alikes (0/O, 1/l/I) because the password is read aloud
    /// or copied by hand to the shop owner.
    /// </summary>
    private static string GeneratePassword() =>
        RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 16);
}
