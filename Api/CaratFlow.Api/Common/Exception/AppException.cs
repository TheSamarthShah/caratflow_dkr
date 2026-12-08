namespace CaratFlow.Api.Common.Exceptions;

public abstract class AppException(string message, string errorCode, int statusCode)
    : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
    public int StatusCode { get; } = statusCode;
}

public sealed class NotFoundException(string message, string errorCode = "NOT_FOUND")
    : AppException(message, errorCode, StatusCodes.Status404NotFound);

public sealed class ValidationException(
    string message,
    IDictionary<string, string[]>? errors = null,
    string errorCode = "VALIDATION_ERROR")
    : AppException(message, errorCode, StatusCodes.Status400BadRequest)
{
    public IDictionary<string, string[]> Errors { get; } = errors ?? new Dictionary<string, string[]>();
}

public sealed class ConflictException(string message, string errorCode = "CONFLICT")
    : AppException(message, errorCode, StatusCodes.Status409Conflict);

public sealed class BusinessRuleException(string message, string errorCode = "BUSINESS_RULE_VIOLATION")
    : AppException(message, errorCode, StatusCodes.Status422UnprocessableEntity);