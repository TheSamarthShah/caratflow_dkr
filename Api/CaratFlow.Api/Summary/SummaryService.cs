using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Utils;
using CaratFlow.Api.Common.Validation;
using Dapper;

namespace CaratFlow.Api.Summary;

/// <summary>The page for one day.</summary>
/// <param name="Day">The day shown; with no day asked for, the last one that has a summary.</param>
/// <param name="Previous">The day before, null before the branch's first day. <paramref name="Next"/>: null after today.</param>
/// <param name="ComesAt">No summary yet: when it comes at the latest ("22:30"), if nobody closes the day before. Null: this day will never have one.</param>
/// <param name="Overdue">It should be here already: the worker is not running, or it fails.</param>
/// <param name="Lines">Codes and values; the page puts them in words (D9).</param>
/// <param name="VoidReasons">Bill id → why it was voided. Read from the bills now, never stored in the summary.</param>
public sealed record SummaryDayDto(
    DateOnly Day, DateOnly? Previous, DateOnly? Next, DateTimeOffset? WrittenAt, string? WrittenBecause, string? ComesAt, bool Overdue,
    DateOnly? LateFrom, DateOnly? LateTo, IReadOnlyList<SummaryLine> Lines, IReadOnlyDictionary<long, string> VoidReasons,
    SummaryMessageDto? Message, bool SendOn);

/// <param name="Error">A code of the last failure, for support.</param>
public sealed record SummaryMessageDto(string Status, int Tries, DateTimeOffset? NextTryAt, DateTimeOffset? EndedAt, string? Error, string Body);

/// <param name="SendAt">HH:mm, Indian time.</param>
/// <param name="CanSend">False: this server has no way to send yet.</param>
/// <param name="RowVersion">0: never saved, these are the defaults.</param>
public sealed record SummarySettingsDto(string SendAt, decimal DiscountLimit, bool SendOn, string? Phone, bool CanSend, int RowVersion);

/// <summary>A class, not a record: a record's ToString would write the phone into a log.</summary>
public sealed class SummarySettingsRequest
{
    public string? SendAt { get; init; }
    public decimal? DiscountLimit { get; init; }
    public bool SendOn { get; init; }
    public string? Phone { get; init; }
    /// <summary>Typed a second time; needed only when the number changes.</summary>
    public string? PhoneAgain { get; init; }
    public int RowVersion { get; init; }
}

public static class SummarySettings
{
    public static readonly TimeOnly DefaultSendAt = new(22, 30);
    public static readonly TimeOnly Earliest = new(12, 0), Latest = new(23, 55);
    public const decimal DefaultDiscountLimit = 2000m;
}

/// <summary>Reads summaries and keeps their settings, both of the signed-in branch only (D2).</summary>
[Scoped]
public sealed partial class SummaryService(
    IClientDb db, IClientContext context, TransactionRunner transactions, ISummarySender sender, TimeProvider clock)
{
    private sealed record Stored(long Id, DateTimeOffset WrittenAt, string WrittenBecause, short Version, string Content);

    public async Task<SummaryDayDto> DayAsync(DateOnly? asked, CancellationToken ct)
    {
        var today = clock.TodayIst();
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        CommandDefinition Sql(string sql, object p) => new(sql, p, tx, cancellationToken: ct);

        var branch = await conn.QuerySingleAsync<(DateOnly? StartsOn, DateOnly? Last, TimeOnly? SendAt, bool SendOn)>(Sql("""
            SELECT (SELECT s.starts_on FROM summary.branch_start s WHERE s.branch_id = @b),
                   (SELECT max(d.business_day) FROM summary.day_summary d WHERE d.branch_id = @b),
                   (SELECT t.send_at FROM summary.setting t WHERE t.branch_id = @b),
                   COALESCE((SELECT t.send_on FROM summary.setting t WHERE t.branch_id = @b), FALSE)
            """, new { b = context.BranchId }));
        var day = asked ?? branch.Last ?? today;

        var stored = await conn.QuerySingleOrDefaultAsync<Stored>(Sql("""
            SELECT id AS "Id", written_at AS "WrittenAt", written_because AS "WrittenBecause", content_version AS "Version", content::text AS "Content"
            FROM summary.day_summary WHERE branch_id = @b AND business_day = @day
            """, new { b = context.BranchId, day }));

        IReadOnlyList<SummaryLine> lines = [];
        var reasons = new Dictionary<long, string>();
        SummaryMessageDto? message = null;
        SummaryBlock? late = null;
        if (stored is not null)
        {
            var content = JsonSerializer.Deserialize<SummaryContent>(stored.Content, JsonSerializerOptions.Web)!;
            lines = SummaryLines.From(day, content);
            late = content.Late;
            var voided = content.Day.Voids.Concat(late?.Voids ?? []).Select(v => v.BillId).ToArray();
            reasons = (await conn.QueryAsync<(long Id, string Reason)>(Sql(
                "SELECT id, void_reason FROM sales.invoice WHERE id = ANY(@voided) AND branch_id = @b AND void_reason IS NOT NULL",
                new { voided, b = context.BranchId }))).ToDictionary(r => r.Id, r => r.Reason);
            message = await conn.QuerySingleOrDefaultAsync<SummaryMessageDto>(Sql("""
                SELECT status AS "Status", tries AS "Tries", CASE WHEN status = 'WAITING' THEN next_try_at END AS "NextTryAt",
                       ended_at AS "EndedAt", last_error AS "Error", body AS "Body"
                FROM summary.message WHERE summary_id = @Id
                """, new { stored.Id }));
        }
        await tx.CommitAsync(ct);

        // The first day may not be stored yet: the worker sees a new branch within 30 seconds.
        var first = branch.StartsOn ?? today;
        var comes = stored is null && day >= first && day <= today;
        var latest = branch.SendAt ?? SummarySettings.DefaultSendAt;
        // Five minutes: the worker runs every 30 seconds, and a server that just started writes the missing days first.
        var overdue = comes && (clock.GetUtcNow().ToIst() - day.ToDateTime(latest)).TotalMinutes > 5;
        return new(day, day > first ? day.AddDays(-1) : null, day < today ? day.AddDays(1) : null,
            stored?.WrittenAt, stored?.WrittenBecause, comes ? Time(latest) : null, overdue,
            late?.From, late?.To, lines, reasons, message, branch.SendOn);
    }

    public async Task<SummarySettingsDto> SettingsAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<SettingRow>(new CommandDefinition(SettingSql, new { b = context.BranchId }, cancellationToken: ct));
        return ToDto(row);
    }

    /// <summary>Checks everything at once and saves. The database checks the OWNER role and the number again (CFD05, CFD06).</summary>
    public async Task<SummarySettingsDto> SaveAsync(SummarySettingsRequest r, CancellationToken ct) =>
        await transactions.ExecuteAsync(async (scope, token) =>
        {
            var stored = await scope.Connection.QuerySingleOrDefaultAsync<SettingRow>(new CommandDefinition(
                SettingSql + " FOR UPDATE", new { b = context.BranchId }, scope.Transaction, cancellationToken: token));
            if ((stored?.RowVersion ?? 0) != r.RowVersion) AppErrors.Conflict(MessageCodes.ConcurrencyConflict, new { Key = context.BranchId });

            var errors = new FieldErrors();
            errors.Required("sendAt", r.SendAt);
            var timeOk = TimeOnly.TryParseExact(r.SendAt, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var sendAt)
                         && sendAt >= SummarySettings.Earliest && sendAt <= SummarySettings.Latest;
            if (!timeOk && !errors.Has("sendAt")) errors.Add(MessageCodes.SummaryTimeInvalid, "sendAt");
            if (r.DiscountLimit is null) errors.Add(MessageCodes.FieldRequired, "discountLimit");
            errors.Decimal("discountLimit", r.DiscountLimit, 14, 2);

            var phone = Mobile(r.Phone);
            if (phone is null && FieldErrors.Clean(r.Phone) is not null) errors.Add(MessageCodes.SummaryPhoneInvalid, "phone");
            else if (phone is null && r.SendOn) errors.Add(MessageCodes.FieldRequired, "phone");
            else if (phone is not null && phone != stored?.Phone && phone != Mobile(r.PhoneAgain)) errors.Add(MessageCodes.SummaryPhoneMismatch, "phoneAgain");
            // Only switching ON is refused: every other setting can still be saved.
            if (r.SendOn && stored?.SendOn != true && !sender.CanSend) errors.Add(MessageCodes.SummaryCannotSend, "sendOn");
            errors.ThrowIfAny();

            // Two first saves at once: the second finds the row and changes nothing, which is the same conflict.
            var version = await scope.Connection.ExecuteScalarAsync<int?>(new CommandDefinition(stored is null
                ? """
                  INSERT INTO summary.setting (branch_id, send_at, discount_limit, send_on, owner_phone)
                  VALUES (@b, @sendAt, @DiscountLimit, @SendOn, @phone) ON CONFLICT DO NOTHING RETURNING row_version
                  """
                : """
                  UPDATE summary.setting SET send_at = @sendAt, discount_limit = @DiscountLimit, send_on = @SendOn, owner_phone = @phone
                  WHERE branch_id = @b AND row_version = @RowVersion RETURNING row_version
                  """, new { b = context.BranchId, sendAt, r.DiscountLimit, r.SendOn, phone, r.RowVersion }, scope.Transaction, cancellationToken: token));
            if (version is null) AppErrors.Conflict(MessageCodes.ConcurrencyConflict, new { Key = context.BranchId });
            return ToDto(new SettingRow(sendAt, r.DiscountLimit!.Value, r.SendOn, phone, version.Value));
        }, ct);

    private sealed record SettingRow(TimeOnly SendAt, decimal DiscountLimit, bool SendOn, string? Phone, int RowVersion);

    private const string SettingSql = """
        SELECT send_at AS "SendAt", discount_limit AS "DiscountLimit", send_on AS "SendOn", owner_phone AS "Phone", row_version AS "RowVersion"
        FROM summary.setting WHERE branch_id = @b
        """;

    private SummarySettingsDto ToDto(SettingRow? s) => s is null
        ? new(Time(SummarySettings.DefaultSendAt), SummarySettings.DefaultDiscountLimit, false, null, sender.CanSend, 0)
        : new(Time(s.SendAt), s.DiscountLimit, s.SendOn, s.Phone, sender.CanSend, s.RowVersion);

    private static string Time(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>However it was typed (98765 43210, 09876543210, +91…) → +919876543210; null when it is no Indian mobile number.</summary>
    private static string? Mobile(string? typed) =>
        PhoneNumbers.Clean(typed) is { } p && PhoneNumbers.IsValid(p) && PhoneNumbers.Canonical(p) is var n && IndianMobile().IsMatch(n) ? "+91" + n : null;

    [GeneratedRegex("^[6-9][0-9]{9}$")]
    private static partial Regex IndianMobile();
}
