using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Exceptions;
using Npgsql;

namespace CaratFlow.Api.Common.Data;

/// <summary>
/// Custom SQLSTATEs raised by our own triggers (class <c>CF</c>), mapped to message codes.
/// A fixed table rather than trusting the exception text: only codes listed here ever reach the client.
/// </summary>
public static class PostgresErrorMap
{
    public const string DocumentPosted = "CFP01";
    public const string VoidReasonRequired = "CFP02";
    public const string VoidOwnerOnly = "CFP03";
    /// <summary>Add-only table (core.daily_rates): UPDATE, DELETE or TRUNCATE refused (migration 107).</summary>
    public const string AddOnly = "CFA01";
    /// <summary>audit.row_change: UPDATE, DELETE or TRUNCATE refused (migration 109, D15).</summary>
    public const string HistoryAppendOnly = "CFH01";
    /// <summary>TRUNCATE on a table with change history refused (migration 109, D15).</summary>
    public const string HistoryTruncateRefused = "CFH02";

    public static AppException? ToAppException(PostgresException ex) => ex.SqlState switch
    {
        HistoryAppendOnly => new AppException(MessageCodes.HistoryAppendOnly, StatusCodes.Status409Conflict, innerException: ex),
        HistoryTruncateRefused => new AppException(MessageCodes.HistoryTruncateRefused, StatusCodes.Status409Conflict, innerException: ex),
        DocumentPosted => new AppException(MessageCodes.DocumentPosted, StatusCodes.Status409Conflict, innerException: ex),
        VoidReasonRequired => new AppException(MessageCodes.VoidReasonRequired, StatusCodes.Status422UnprocessableEntity, field: "reason", innerException: ex),
        VoidOwnerOnly => new AppException(MessageCodes.VoidOwnerOnly, StatusCodes.Status403Forbidden, innerException: ex),
        AddOnly => new AppException(MessageCodes.RateAddOnly, StatusCodes.Status409Conflict, innerException: ex),
        _ => null,
    };
}
