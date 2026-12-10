using System.Text.RegularExpressions;

namespace CaratFlow.Api.Common.Utils;

public static partial class MessageUtil
{
    [GeneratedRegex(@"\{\{\s*(\w+)\s*\}\}", RegexOptions.Compiled)]
    private static partial Regex TokenRegex();

    public static string Format(string template, IReadOnlyDictionary<string, object?>? values)
    {
        if (string.IsNullOrEmpty(template) || values is null || values.Count == 0)
            return template;

        return TokenRegex().Replace(template, match =>
        {
            var key = match.Groups[1].Value;
            return values.TryGetValue(key, out var val) && val is not null
                ? val.ToString() ?? string.Empty
                : match.Value;
        });
    }

    public static string NormalizeLang(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return "en";
        // Handles headers like "gu-IN,gu;q=0.9,en;q=0.8" -> "gu"
        return lang.Split(',', ';', '-')[0].Trim().ToLowerInvariant();
    }
}