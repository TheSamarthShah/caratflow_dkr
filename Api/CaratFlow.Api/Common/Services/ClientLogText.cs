using System.Text;
using System.Text.RegularExpressions;

namespace CaratFlow.Api.Common.Services;

/// <summary>
/// Makes what a browser reports (POST api/common/client-log, open without sign-in) safe to write into the log:
/// one line per entry (no line break or control character from outside, so nobody can forge a log line), short
/// fields, and nothing secret or personal: tokens, passwords, PAN, phone and Aadhaar numbers, e-mail addresses and
/// the address's query string (search text, customer names) are masked or cut off.
/// </summary>
public static partial class ClientLogText
{
    public const int MaxBodyBytes = 16 * 1024;
    public const int PerAddressPerMinute = 30;
    public const int MessageMax = 500;
    public const int StackMax = 2000;
    public const int UrlMax = 200;
    public const int ContextMax = 60;
    public const int TraceIdMax = 32;

    private const string Hidden = "[hidden]";

    // [GeneratedRegex] (.NET 7+): the regex is compiled to C# at build time (fast, no start-up cost). The timeout stops
    // a pathological input from holding a thread; on a timeout the whole text is dropped (see Mask).
    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]*", RegexOptions.None, 200)]
    private static partial Regex Jwt();

    [GeneratedRegex(@"\b(bearer|basic)\s+[^\s""',;]+", RegexOptions.IgnoreCase, 200)]
    private static partial Regex AuthScheme();

    // "password": "x", password=x, refreshToken: x, … (also inside JSON).
    [GeneratedRegex(@"(""?\w*(?:password|passwd|pwd|token|secret|otp|cookie|authorization)\w*""?\s*[:=]\s*)(""[^""]*""|[^\s,;&}]+)",
        RegexOptions.IgnoreCase, 200)]
    private static partial Regex SecretField();

    [GeneratedRegex(@"\b[A-Za-z]{5}[0-9]{4}[A-Za-z]\b", RegexOptions.None, 200)]
    private static partial Regex Pan();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.None, 200)]
    private static partial Regex Email();

    // 10 or more digits, single spaces or dashes allowed between them: phone, Aadhaar, account and card numbers.
    // A script position (main.js:1:123456) has colons, so it stays readable.
    [GeneratedRegex(@"(?<!\d)\d(?:[ -]?\d){9,}(?!\d)", RegexOptions.None, 200)]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"\r\n|\r|\n|\u2028|\u2029")]
    private static partial Regex LineBreak();

    /// <summary>One line: control and line-separator characters become spaces, secrets are masked, then it is cut.</summary>
    public static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = Mask(OneLine(value));
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Length <= max ? text : text[..max] + "...[cut]";
    }

    /// <summary>A stack keeps its lines, joined by " | " on one log line.</summary>
    public static string? CleanStack(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Clean(string.Join(" | ", LineBreak().Split(value).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim())), max);
    }

    /// <summary>The page address without its query or fragment (they may hold search text or a customer's name).</summary>
    public static string? CleanUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var cut = value.IndexOfAny(['?', '#']);
        return Clean(cut >= 0 ? value[..cut] : value, UrlMax);
    }

    /// <summary>Letters, digits and dashes only, as the browser makes it (CF-UI-XXXXXXXX).</summary>
    public static string CleanTraceId(string? value)
    {
        var id = new string((value ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').Take(TraceIdMax).ToArray());
        return id.Length == 0 ? "CF-UI-UNKNOWN" : id;
    }

    private static string OneLine(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            var category = char.GetUnicodeCategory(c);
            var unsafeChar = char.IsControl(c)
                             || category is System.Globalization.UnicodeCategory.LineSeparator
                                 or System.Globalization.UnicodeCategory.ParagraphSeparator
                                 or System.Globalization.UnicodeCategory.Format; // bidi overrides, zero-width marks
            if (!unsafeChar) sb.Append(c);
            else if (sb.Length == 0 || sb[^1] != ' ') sb.Append(' '); // CR LF → one space
        }
        return sb.ToString();
    }

    private static string Mask(string text)
    {
        try
        {
            text = Jwt().Replace(text, Hidden);
            text = AuthScheme().Replace(text, m => $"{m.Groups[1].Value} {Hidden}");
            text = SecretField().Replace(text, m => m.Groups[1].Value + Hidden);
            text = Pan().Replace(text, Hidden);
            text = Email().Replace(text, Hidden);
            return LongNumber().Replace(text, Hidden);
        }
        catch (RegexMatchTimeoutException)
        {
            return "[not logged: could not be checked]";
        }
    }
}
