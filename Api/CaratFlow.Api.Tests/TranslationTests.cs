using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>
/// Hindi and Gujarati (D9). The source of both is Translations/{hi,gu}.csv; seeds 900/901 are made from them by
/// make-seeds.mjs. These tests read the database the seeds filled, so they also prove the seeds are in step with the CSVs.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class TranslationTests(PostgresFixture db)
{
    public static readonly string[] Languages = ["hi", "gu"];

    /// <summary>Codes that stay English on purpose: only printed pages use them, and prints are English (D9).</summary>
    private static bool EnglishOnly(string code) => code.StartsWith("PRINT_", StringComparison.Ordinal);

    private sealed record Row(string Code, string Lang, string? Title, string Text);

    private async Task<Dictionary<(string Code, string Lang), Row>> TextsAsync()
    {
        await using var conn = new NpgsqlConnection(db.ControlConnectionString);
        var rows = await conn.QueryAsync<Row>(
            "SELECT message_code AS code, lang_code AS lang, title, message_text AS text FROM core.app_message_translations");
        return rows.ToDictionary(r => (r.Code, r.Lang));
    }

    // [GeneratedRegex] (.NET 7+): the regex is compiled to C# at build time, so no parsing or compiling at run time.
    [GeneratedRegex(@"\{\{\s*(\w+)\s*\}\}")]
    private static partial Regex Placeholder();

    // Key names a text tells the user to press. In English "Enter" is also a verb ("Enter a valid PAN"), so there it
    // counts only as "press Enter", "Enter opens", "Enter pick", "Enter to ..."; a translation writes it only as the key.
    private const string Keys = @"(?:Ctrl|Alt|Shift)\+(?:F\d{1,2}|[A-Z0-9↑↓]|Enter)|F\d{1,2}|Esc|Tab";
    [GeneratedRegex(@"(?<![\w+])(?:" + Keys + @"|(?<=[Pp]ress )Enter|Enter(?= (?:opens|pick|to )))(?!\w)")]
    private static partial Regex EnglishKey();
    [GeneratedRegex(@"(?<![\w+])(?:" + Keys + @"|Enter)(?!\w)")]
    private static partial Regex TranslatedKey();
    [GeneratedRegex(@"\d+(?:[.,]\d+)*")]
    private static partial Regex Number();
    /// <summary>Devanagari and Gujarati digits: amounts, weights and dates always use 0-9.</summary>
    [GeneratedRegex("[\u0966-\u096F\u0AE6-\u0AEF]")]
    private static partial Regex IndicDigit();

    private static string[] Sorted(Regex rx, string text) => rx.Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Every_text_has_Hindi_and_Gujarati_with_the_same_placeholders_keys_numbers_and_rupee_signs()
    {
        var texts = await TextsAsync();
        var waiting = NotTranslated();
        var problems = new List<string>();
        foreach (var en in texts.Values.Where(r => r.Lang == "en" && !EnglishOnly(r.Code) && !waiting.Contains(r.Code)))
        foreach (var lang in Languages)
        {
            if (!texts.TryGetValue((en.Code, lang), out var tr)) { problems.Add($"{lang} {en.Code}: missing"); continue; }
            if (string.IsNullOrWhiteSpace(tr.Text)) problems.Add($"{lang} {en.Code}: empty");
            if (en.Title is null != tr.Title is null || (tr.Title is not null && tr.Title.Trim() == ""))
                problems.Add($"{lang} {en.Code}: title {(en.Title is null ? "where English has none" : "missing")}");
            void Same(string what, string[] a, string[] b)
            {
                if (!a.SequenceEqual(b)) problems.Add($"{lang} {en.Code}: {what} [{string.Join(" ", a)}] vs [{string.Join(" ", b)}]");
            }
            Same("placeholders", Sorted(Placeholder(), en.Text), Sorted(Placeholder(), tr.Text));
            Same("keys", Sorted(EnglishKey(), en.Text), Sorted(TranslatedKey(), tr.Text));
            Same("numbers", Sorted(Number(), en.Text), Sorted(Number(), tr.Text));
            Same("₹ signs", [en.Text.Count(c => c == '₹').ToString()], [tr.Text.Count(c => c == '₹').ToString()]);
            if (IndicDigit().IsMatch(tr.Text + tr.Title)) problems.Add($"{lang} {en.Code}: Hindi/Gujarati digits");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public async Task The_list_of_texts_not_translated_yet_only_names_texts_that_really_wait()
    {
        var texts = await TextsAsync();
        var problems = new List<string>();
        foreach (var code in NotTranslated())
        {
            if (!texts.ContainsKey((code, "en"))) problems.Add($"{code}: no such code");
            foreach (var lang in Languages.Where(l => texts.ContainsKey((code, l)))) problems.Add($"{code}: has {lang} now, take it off the list");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public async Task The_database_holds_exactly_the_CSV_texts_and_each_was_made_from_the_current_English()
    {
        var texts = await TextsAsync();
        var problems = new List<string>();
        foreach (var lang in Languages)
        foreach (var row in ReadCsv(lang))
        {
            if (!texts.TryGetValue((row.Code, "en"), out var en)) { problems.Add($"{lang}.csv {row.Code}: no such code"); continue; }
            // The English changed after it was translated: the translation may say something else now.
            if (row.English != en.Text || NullIfEmpty(row.EnglishTitle) != en.Title)
                problems.Add($"{lang}.csv {row.Code}: translated from an older English; check the translation, then copy the new English in");
            if (!texts.TryGetValue((row.Code, lang), out var db) || db.Text != row.Text || db.Title != NullIfEmpty(row.Title))
                problems.Add($"{lang}.csv {row.Code}: not what the seed stored; run make-seeds.mjs");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public async Task Running_the_seeds_again_brings_a_corrected_text_into_an_existing_database()
    {
        var right = ReadCsv("hi").First(r => r.Code == MessageCodes.LoginFailed).Text;
        await using (var conn = new NpgsqlConnection(db.ControlConnectionString))
            await conn.ExecuteAsync("UPDATE core.app_message_translations SET message_text = 'OLD WORD' WHERE message_code = @c AND lang_code = 'hi'",
                new { c = MessageCodes.LoginFailed });

        DatabaseMigrator.MigrateControl(db.ControlConnectionString);

        var texts = await TextsAsync();
        Assert.Equal(right, texts[(MessageCodes.LoginFailed, "hi")].Text);
    }

    [Theory]
    [InlineData("hi")]
    [InlineData("gu")]
    public async Task The_browser_gets_the_chosen_language_and_English_where_a_text_is_not_translated(string lang)
    {
        var messages = Messages();
        var en = await messages.GetClientBundleAsync("en");
        var bundle = await messages.GetClientBundleAsync(lang);
        Assert.Equal(lang, bundle.Lang);
        Assert.Equal(en.Messages.Keys.Order(), bundle.Messages.Keys.Order());
        Assert.NotEqual(en.Messages["SIGNIN_SUBMIT"].Text, bundle.Messages["SIGNIN_SUBMIT"].Text);
        // Not translated (prints are English): the English text, never the bare code.
        Assert.Equal(en.Messages["PRINT_DATE"].Text, bundle.Messages["PRINT_DATE"].Text);
        Assert.DoesNotContain(bundle.Messages, m => string.IsNullOrWhiteSpace(m.Value.Text) || m.Value.Text == m.Key);
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("xx-YY")]
    [InlineData("")]
    public async Task An_unknown_language_is_English(string lang)
    {
        var messages = Messages();
        var en = await messages.GetClientBundleAsync("en");
        var bundle = await messages.GetClientBundleAsync(lang);
        Assert.All(en.Messages, m => Assert.Equal(m.Value.Text, bundle.Messages[m.Key].Text));
        Assert.Equal(en.Messages["SIGNIN_SUBMIT"].Text, (await messages.GetAsync("SIGNIN_SUBMIT", lang)).Text);
    }

    [Theory]
    [InlineData("hi", "hi")]
    [InlineData("gu-IN,gu;q=0.9,en;q=0.8", "gu")]
    [InlineData("en", "en")]
    public async Task A_server_error_comes_in_the_language_the_browser_asked_for(string acceptLanguage, string lang)
    {
        var http = db.App.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(db.ClientA.Code, "nobody." + Guid.NewGuid().ToString("N")[..8], "wrong-password")),
        };
        request.Headers.Add("Accept-Language", acceptLanguage);
        request.Headers.Add(CaratFlowApp.RemoteIpHeader, $"10.77.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}");

        var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var message = (await response.ReadAsync<object>()).Messages.Single();
        Assert.Equal(MessageCodes.LoginFailed, message.Code);
        Assert.Equal((await TextsAsync())[(MessageCodes.LoginFailed, lang)].Text, message.Text);
    }

    private MessageService Messages()
    {
        var messages = db.App.Services.GetRequiredService<MessageService>();
        messages.InvalidateCache(); // another test may have changed a text in the database
        return messages;
    }

    /// <summary>
    /// Translations/not-translated.csv: texts that came with the evening summary, udhaar, stock import and tag labels and have
    /// no Hindi and Gujarati yet; the app shows their English. The list may only get shorter: a new text needs its translation.
    /// </summary>
    private static HashSet<string> NotTranslated() =>
        ParseCsv(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Translations", "not-translated.csv"), Encoding.UTF8))
            .Skip(1).Select(r => r[0]).ToHashSet(StringComparer.Ordinal);

    private static string? NullIfEmpty(string s) => s == "" ? null : s;

    private sealed record CsvRow(string Code, string EnglishTitle, string English, string Title, string Text);

    private static IEnumerable<CsvRow> ReadCsv(string lang)
    {
        var rows = ParseCsv(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Translations", $"{lang}.csv"), Encoding.UTF8));
        Assert.Equal(new[] { "code", "english_title", "english", "title", "text" }, rows[0]);
        return rows.Skip(1).Select(r => new CsvRow(r[0], r[1], r[2], r[3], r[4]));
    }

    /// <summary>RFC 4180, as make-seeds.mjs reads it: quoted fields may hold commas, line breaks and "" for a quote.</summary>
    private static List<string[]> ParseCsv(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                rows.Add([.. row]); row.Clear(); // [.. row]: a C# 12 collection expression, here a copy of the list as an array
            }
            else if (c != '\uFEFF') field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add([.. row]); }
        return rows.Where(r => r.Length > 1 || r[0] != "").ToList();
    }
}
