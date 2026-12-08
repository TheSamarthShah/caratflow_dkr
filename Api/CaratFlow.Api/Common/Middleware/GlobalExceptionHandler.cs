using CaratFlow.Api.Common.Exceptions;
using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

namespace CaratFlow.Api.Common.Middleware;

public sealed record ApiErrorResponse(
    int Status,
    string Code,
    string Message,
    string TraceId,
    IDictionary<string, string[]>? Errors = null);

public sealed class GlobalExceptionHandler(
    ILogger<GlobalExceptionHandler> logger,
    IHostEnvironment env) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken ct)
    {
        var traceId = httpContext.TraceIdentifier;

        var (status, code, message, errors) = exception switch
        {
            ValidationException ex => (ex.StatusCode, ex.ErrorCode, ex.Message, ex.Errors),
            AppException ex => (ex.StatusCode, ex.ErrorCode, ex.Message, (IDictionary<string, string[]>?)null),

            // PostgreSQL unique violation (e.g., duplicate party_code or purity code)
            PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg => (
                StatusCodes.Status409Conflict,
                "DUPLICATE_RECORD",
                $"A record with the same value already exists ({pg.ConstraintName}).",
                null),

            // PostgreSQL FK violation (e.g., trying to delete a referenced master)
            PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } => (
                StatusCodes.Status409Conflict,
                "RECORD_IN_USE",
                "This record is referenced by other transactions and cannot be deleted. Discontinue it instead.",
                null),

            _ => (
                StatusCodes.Status500InternalServerError,
                "INTERNAL_SERVER_ERROR",
                env.IsDevelopment() ? exception.Message : "An unexpected error occurred.",
                null)
        };

        if (status >= 500)
        {
            logger.LogError(exception, "Unhandled exception [{TraceId}]: {Message}", traceId, exception.Message);
        }
        else
        {
            logger.LogWarning("Handled {Status} [{Code}] [{TraceId}]: {Message}", status, code, traceId, message);
        }

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(
            new ApiErrorResponse(status, code, message, traceId, errors),
            ct);

        return true;
    }
}