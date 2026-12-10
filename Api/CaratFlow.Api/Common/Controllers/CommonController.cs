using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Common.Controllers;

public sealed record ClientErrorLogRequest(
    string ClientTraceId,
    string Message,
    string? StackTrace,
    string? Url,
    string? UserAgent,
    string? Context);

[ApiController]
[Route("api/common")]
public sealed class CommonController(
    MessageService messageService,
    ILogger<CommonController> logger) : ControllerBase
{
    [HttpGet("messages")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<ClientMessageBundle>>> GetClientMessages(
        [FromQuery] string lang = "en",
        CancellationToken ct = default)
    {
        var bundle = await messageService.GetClientBundleAsync(lang, ct);
        return Ok(ApiResponse<ClientMessageBundle>.Ok(bundle, HttpContext.TraceIdentifier));
    }

    [HttpPost("client-log")]
    [AllowAnonymous]
    public ActionResult<ApiResponse<bool>> LogClientError([FromBody] ClientErrorLogRequest request)
    {
        var safeTraceId = Truncate(request.ClientTraceId, 32) ?? "CF-UI-UNKNOWN";
        var safeMessage = Truncate(request.Message, 1000) ?? "Unknown client error";
        var safeUrl = Truncate(request.Url, 500) ?? "unknown";
        var safeStack = Truncate(request.StackTrace, 4000);

        logger.LogError(
            "Client Error [{ClientTraceId}] at {ClientUrl} ({Context}) | {ErrorMessage}{NewLine}{ClientStack}",
            safeTraceId,
            safeUrl,
            Truncate(request.Context, 100) ?? "Unhandled",
            safeMessage,
            Environment.NewLine,
            safeStack ?? "No stack trace");

        return Ok(ApiResponse<bool>.Ok(true, HttpContext.TraceIdentifier));
    }

    [HttpGet("ping")]
    [AllowAnonymous]
    public ActionResult<ApiResponse<DateTimeOffset>> Ping() =>
        Ok(ApiResponse<DateTimeOffset>.Ok(DateTimeOffset.UtcNow, HttpContext.TraceIdentifier));

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Length <= maxLength ? value : value[..maxLength] + "...[truncated]";
    }
}