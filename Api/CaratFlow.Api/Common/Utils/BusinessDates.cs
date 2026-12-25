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

    /// <summary>An instant on an Indian clock.</summary>
    public static DateTime ToIst(this DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, India).DateTime;

    /// <summary>
    /// The instant an Indian calendar day starts (00:00 IST = 18:30 UTC the day before), for timestamp ranges. Given in
    /// UTC (offset 0): Npgsql binds a DateTimeOffset to <c>timestamptz</c> only with offset 0.
    /// </summary>
    public static DateTimeOffset StartOfIstDay(this DateOnly day)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, India.GetUtcOffset(midnight)).ToUniversalTime();
    }

    /// <summary>Indian financial year, named by the April it starts in: 31 March 2027 is 2026, 1 April 2027 is 2027.</summary>
    public static short FiscalYear(this DateOnly date) => (short)(date.Month >= 4 ? date.Year : date.Year - 1);
}
