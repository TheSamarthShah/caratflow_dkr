using CaratFlow.Api.Common.Data;

namespace CaratFlow.Api.Common.Utils;

/// <summary>Business dates are Indian calendar days; the server and PostgreSQL run in UTC. The one place that converts.</summary>
public static class BusinessDates
{
    private static readonly TimeZoneInfo India = TimeZoneInfo.FindSystemTimeZoneById(GridQuerySql.BusinessTimeZone);

    /// <summary>Today in India. From 18:30 UTC on, that is already the next day.</summary>
    public static DateOnly TodayIst(this TimeProvider clock) => clock.GetUtcNow().ToIstDate();

    public static DateOnly ToIstDate(this DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, India).DateTime);
}
