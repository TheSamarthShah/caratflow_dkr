using System.Globalization;
using System.Text.RegularExpressions;

namespace CaratFlow.Api.Common.Utils;

public static partial class MessageUtil
{
    /// <summary>
    /// 12,34,567.89. By hand rather than CultureInfo("en-IN"): a container without ICU data has no cultures, and would group
    /// by thousands.
    /// </summary>
    public static readonly NumberFormatInfo Indian = NumberFormatInfo.ReadOnly(new()
    {
        NumberGroupSizes = [3, 2], NumberGroupSeparator = ",", NumberDecimalSeparator = ".", NegativeSign = "-",
    });

    [GeneratedRegex(@"(₹?)\{\{\s*(\w+)\s*\}\}", RegexOptions.Compiled)]
    private static partial Regex TokenRegex();

    /// <summary>Fills in <c>{{name}}</c>. A number right after ₹ is written like on the screens: ₹2,00,000.00.</summary>
    public static string Format(string template, IReadOnlyDictionary<string, object?>? values)
    {
        if (string.IsNullOrEmpty(template) || values is null || values.Count == 0)
            return template;

        return TokenRegex().Replace(template, match =>
        {
            var (sign, key) = (match.Groups[1].Value, match.Groups[2].Value);
            if (!values.TryGetValue(key, out var val) || val is null) return match.Value;
            // "##" at the end: a third decimal is never hidden.
            return sign + (sign != "" && val is decimal or int or long ? ((IFormattable)val).ToString("#,##0.00##", Indian) : val.ToString());
        });
    }

    public static string NormalizeLang(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return "en";
        // Handles headers like "gu-IN,gu;q=0.9,en;q=0.8" -> "gu"
        return lang.Split(',', ';', '-')[0].Trim().ToLowerInvariant();
    }
}