using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Services;
using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

namespace CaratFlow.Api.Common.Middleware;

public sealed class GlobalExceptionHandler(
    MessageService messageService,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken ct)
    {
        var traceId = httpContext.TraceIdentifier;
        var lang = httpContext.Request.Headers.AcceptLanguage.FirstOrDefault() ?? "en";

        int statusCode;
        var messages = new List<ApiMessage>();

        // Our own trigger errors (D6 guard) reached here without passing through a repository: same response.
        if (exception is PostgresException pgEx && PostgresErrorMap.ToAppException(pgEx) is { } mappedEx)
        {
            exception = mappedEx;
        }

        switch (exception)
        {
            case AppException appEx:
                statusCode = appEx.StatusCode;
                foreach (var err in appEx.Errors)
                {
                    var msg = await messageService.GetAsync(
                        err.MessageCode, lang, err.Field, err.Parameters, ct);
                    messages.Add(msg);
                }
                break;

            case PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg:
                statusCode = StatusCodes.Status409Conflict;
                messages.Add(await messageService.GetAsync(
                    MessageCodes.DuplicateRecord,
                    lang,
                    parameters: new Dictionary<string, object?> { ["constraint"] = pg.ConstraintName },
                    ct: ct));
                break;

            case PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation }:
                statusCode = StatusCodes.Status409Conflict;
                messages.Add(await messageService.GetAsync(
                    MessageCodes.RecordInUse, lang, ct: ct));
                break;

            default:
                statusCode = StatusCodes.Status500InternalServerError;
                messages.Add(await messageService.GetAsync(
                    MessageCodes.InternalError,
                    lang,
                    parameters: new Dictionary<string, object?> { ["traceId"] = traceId },
                    ct: ct));
                break;
        }

        if (statusCode >= 500)
        {
            logger.LogError(
                exception,
                "Unhandled {Status} [{TraceId}] {Method} {Path}",
                statusCode, traceId, httpContext.Request.Method, httpContext.Request.Path);
        }
        else if (exception.InnerException is not null)
        {
            logger.LogWarning(
                exception.InnerException,
                "Handled {Status} [{TraceId}] {Method} {Path} | Codes: {Codes}",
                statusCode, traceId, httpContext.Request.Method, httpContext.Request.Path,
                string.Join(",", messages.Select(m => m.Code)));
        }
        else
        {
            logger.LogWarning(
                "Handled {Status} [{TraceId}] {Method} {Path} | Codes: {Codes}",
                statusCode, traceId, httpContext.Request.Method, httpContext.Request.Path,
                string.Join(",", messages.Select(m => m.Code)));
        }

        httpContext.Response.StatusCode = statusCode;
        var response = ApiResponse<object>.Fail(traceId, [.. messages]);
        await httpContext.Response.WriteAsJsonAsync(response, ct);

        return true;
    }
}