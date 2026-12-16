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

    public static AppException? ToAppException(PostgresException ex) => ex.SqlState switch
    {
        DocumentPosted => new AppException(MessageCodes.DocumentPosted, StatusCodes.Status409Conflict, innerException: ex),
        VoidReasonRequired => new AppException(MessageCodes.VoidReasonRequired, StatusCodes.Status422UnprocessableEntity, field: "reason", innerException: ex),
        VoidOwnerOnly => new AppException(MessageCodes.VoidOwnerOnly, StatusCodes.Status403Forbidden, innerException: ex),
        _ => null,
    };
}
