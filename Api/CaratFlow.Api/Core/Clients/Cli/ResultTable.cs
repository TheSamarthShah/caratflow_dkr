using System.Globalization;
using System.Text;

namespace CaratFlow.Api.Core.Clients.Cli;

/// <summary>Plain-text table for terminals and CI logs: left-aligned columns, a dashed rule under the header.</summary>
public static class ResultTable
{
    /// <summary>Longest error text shown in the table; the full text is in control.client.last_migration_error.</summary>
    public const int MaxErrorWidth = 100;

    public static string ForMigrations(IReadOnlyList<ClientMigrationResult> results)
    {
        string[] headers = ["CLIENT", "DATABASE", "STATUS", "SCHEMA VERSION", "RUN", "TIME", "ERROR"];
        var rows = results.Select(r => new[]
        {
            r.ClientCode,
            r.DbName,
            r.Ok ? "OK" : "FAILED",
            r.SchemaVersion ?? "-",
            r.ScriptsRun.ToString(CultureInfo.InvariantCulture),
            r.Duration.TotalSeconds.ToString("0.0s", CultureInfo.InvariantCulture),
            OneLine(r.Error, MaxErrorWidth),
        }).ToList();

        var ok = results.Count(r => r.Ok);
        return Render(headers, rows)
            + $"{results.Count} client(s): {ok} OK, {results.Count - ok} failed.{Environment.NewLine}";
    }

    public static string Render(IReadOnlyList<string> headers, IReadOnlyList<string[]> rows)
    {
        var widths = headers.Select((h, i) => Math.Max(h.Length, rows.Count == 0 ? 0 : rows.Max(r => r[i].Length))).ToArray();
        var sb = new StringBuilder();

        AppendRow(sb, headers, widths);
        AppendRow(sb, widths.Select(w => new string('-', w)).ToArray(), widths);
        foreach (var row in rows) AppendRow(sb, row, widths);
        return sb.ToString();
    }

    private static void AppendRow(StringBuilder sb, IReadOnlyList<string> cells, int[] widths)
    {
        var line = string.Join("  ", cells.Select((c, i) => c.PadRight(widths[i])));
        sb.AppendLine(line.TrimEnd()); // no trailing spaces, e.g. when the error column is empty
    }

    private static string OneLine(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= max ? line : line[..(max - 3)] + "...";
    }
}
