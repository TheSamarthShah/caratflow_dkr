namespace CaratFlow.Api.Core.Clients.Cli;

/// <summary>A parsed command line: the command (e.g. <c>migrate clients</c>), its options and flags.</summary>
public sealed record CliCommand(
    string Name,
    IReadOnlyDictionary<string, string> Options,
    IReadOnlySet<string> Flags)
{
    public string? Option(string name) => Options.GetValueOrDefault(name);
    public bool Has(string flag) => Flags.Contains(flag);
}

/// <summary>Bad command line: the message is printed above the usage text, exit code 2.</summary>
public sealed class CliUsageException(string message) : Exception(message);

/// <summary>
/// Hand-rolled parser for the few admin commands (no System.CommandLine dependency).
/// Accepts <c>--name value</c> and <c>--name=value</c>; rejects unknown, duplicate or missing options.
/// </summary>
public static class CliArgs
{
    public const string MigrateControl = "migrate control";
    public const string MigrateClients = "migrate clients";
    public const string ClientCreate = "client create";
    public const string ClientSetBranchState = "client set-branch-state";
    public const string ClientSetEstimateDays = "client set-estimate-days";
    public const string ClientSetCashLimit = "client set-cash-limit";
    public const string ClientSetOldGoldLimit = "client set-old-gold-limit";
    public const string UserResetPassword = "user reset-password";

    public const string Usage = """
        Usage:
          CaratFlow.Api migrate control
          CaratFlow.Api migrate clients [--client CODE]
          CaratFlow.Api client create --code CODE --name NAME --owner-login LOGIN --state-code NN [--owner-password-stdin]
          CaratFlow.Api client set-branch-state --client CODE --branch BRANCH --state-code NN
          CaratFlow.Api client set-estimate-days --client CODE --days N
          CaratFlow.Api client set-cash-limit --client CODE --amount RUPEES
          CaratFlow.Api client set-old-gold-limit --client CODE --amount RUPEES
          CaratFlow.Api user reset-password --client CODE --login NAME

        client create reads the owner password from stdin with --owner-password-stdin;
        without it, a random password is generated and printed once.
        --state-code is the 2-digit GST state of the shop (24 = Gujarat): it decides CGST + SGST or IGST on every bill.
        client create sets it on the MAIN branch. client set-branch-state changes it later (BRANCH = branch code, e.g. MAIN),
        but refuses once the branch has posted bills, and while it has held drafts.
        client set-estimate-days: how long the price of a new estimate is good for, 0 (that day only) to 30 days.
        client set-cash-limit: the largest cash difference (in rupees, e.g. 100 or 50.50) a day may close with, without a
        reason (0 = every difference needs one, at most 100000).
        client set-old-gold-limit: the largest difference (in rupees) between a bill's old gold and its second weighing
        without a reason (0 = every difference needs one, at most 100000).
        user reset-password prints a temporary password once; it must be changed at the next sign-in.
        Exit codes: 0 = all OK, 1 = failed or refused, 2 = bad command line.
        """;

    private sealed record Spec(string[] Options, string[] Required, string[] Flags);

    private static readonly Dictionary<string, Spec> Commands = new(StringComparer.Ordinal)
    {
        [MigrateControl] = new([], [], []),
        [MigrateClients] = new(["--client"], [], []),
        [ClientCreate] = new(["--code", "--name", "--owner-login", "--state-code"], ["--code", "--name", "--owner-login", "--state-code"], ["--owner-password-stdin"]),
        [ClientSetBranchState] = new(["--client", "--branch", "--state-code"], ["--client", "--branch", "--state-code"], []),
        [ClientSetEstimateDays] = new(["--client", "--days"], ["--client", "--days"], []),
        [ClientSetCashLimit] = new(["--client", "--amount"], ["--client", "--amount"], []),
        [ClientSetOldGoldLimit] = new(["--client", "--amount"], ["--client", "--amount"], []),
        [UserResetPassword] = new(["--client", "--login"], ["--client", "--login"], []),
    };

    /// <summary>True when the process was started as an admin command instead of the web API.</summary>
    public static bool IsCliInvocation(string[] args) => args is ["migrate" or "client" or "user", ..];

    public static CliCommand Parse(string[] args)
    {
        if (args.Length < 2) throw new CliUsageException("Missing command.");

        var name = $"{args[0]} {args[1]}";
        if (!Commands.TryGetValue(name, out var spec)) throw new CliUsageException($"Unknown command '{name}'.");

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 2; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal)) throw new CliUsageException($"Unexpected argument '{arg}'.");

            var eq = arg.IndexOf('=');
            var key = eq < 0 ? arg : arg[..eq];

            if (spec.Flags.Contains(key))
            {
                if (eq >= 0) throw new CliUsageException($"{key} takes no value.");
                if (!flags.Add(key)) throw new CliUsageException($"{key} given twice.");
                continue;
            }
            if (!spec.Options.Contains(key)) throw new CliUsageException($"Unknown option '{key}' for '{name}'.");
            if (options.ContainsKey(key)) throw new CliUsageException($"{key} given twice.");

            string value;
            if (eq >= 0) value = arg[(eq + 1)..];
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) value = args[++i];
            else throw new CliUsageException($"{key} needs a value.");

            if (string.IsNullOrWhiteSpace(value)) throw new CliUsageException($"{key} needs a value.");
            options[key] = value;
        }

        var missing = spec.Required.Where(r => !options.ContainsKey(r)).ToArray();
        if (missing.Length > 0) throw new CliUsageException($"Missing {string.Join(", ", missing)}.");

        return new CliCommand(name, options, flags);
    }
}
