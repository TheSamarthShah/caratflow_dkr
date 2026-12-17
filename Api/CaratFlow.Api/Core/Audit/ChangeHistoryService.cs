using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Validation;

namespace CaratFlow.Api.Core.Audit;

/// <summary>The change history report (D15): checks the filters, then reads <see cref="ChangeHistoryRepository"/>.</summary>
[Scoped]
public sealed class ChangeHistoryService(ChangeHistoryRepository repository, TimeProvider clock)
{
    /// <summary>The longest range one report may span (keeps it a quick indexed range read).</summary>
    private const int MaxDays = 366;
    private const int DefaultDays = 30;

    /// <summary>Today's business date: the Indian calendar day (the server and PostgreSQL run in UTC).</summary>
    private DateOnly TodayIst() => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(GridQuerySql.BusinessTimeZone)).DateTime);

    public async Task<(IReadOnlyList<ChangeHistoryRow> Rows, PaginationMeta Meta)> QueryAsync(ChangeHistoryRequest request, CancellationToken ct)
    {
        var to = request.ToDate ?? TodayIst();
        var from = request.FromDate ?? to.AddDays(-(DefaultDays - 1));
        var table = Blank(request.TableName);

        var errors = new FieldErrors();
        if (table is not null && !ChangeHistoryTables.All.Contains(table)) errors.Add(MessageCodes.AuditTableInvalid, "tableName");
        if (to < from) errors.Add(MessageCodes.DateRangeInvalid, "toDate");
        else if (to.DayNumber - from.DayNumber >= MaxDays) errors.Add(MessageCodes.DateRangeTooLong, "toDate", new { days = MaxDays });
        errors.ThrowIfAny();

        var page = await repository.QueryAsync(
            table, Blank(request.RowKey), Blank(request.UserId), from, to,
            request.Query ?? new GridQueryRequest(null, null, null, null), ct);
        return (page.Rows, page.Meta);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
