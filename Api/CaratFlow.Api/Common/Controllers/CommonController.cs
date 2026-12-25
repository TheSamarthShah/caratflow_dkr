using System.Text.Json;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CaratFlow.Api.Common.Controllers;

public sealed record ClientErrorLogRequest(
    string? ClientTraceId,
    string? Message,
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

    /// <summary>
    /// Open without sign-in (the sign-in page reports its errors too), so it is kept small: a body limit, a limit per
    /// address (<see cref="ClientLogPolicy"/>), short fields on ONE log line, and nothing secret or personal written
    /// (<see cref="ClientLogText"/>). The user agent is not logged.
    /// </summary>
    [HttpPost("client-log")]
    [AllowAnonymous]
    [RequestSizeLimit(ClientLogText.MaxBodyBytes)]
    [EnableRateLimiting(ClientLogPolicy.Name)]
    public async Task<ActionResult<ApiResponse<bool>>> LogClientError(CancellationToken ct)
    {
        // The body is read here, at most MaxBodyBytes + 1, whatever the server in front does with RequestSizeLimit
        // (a chunked body has no Content-Length to check up front).
        if (Request.ContentLength > ClientLogText.MaxBodyBytes) return StatusCode(StatusCodes.Status413PayloadTooLarge);
        var buffer = new byte[ClientLogText.MaxBodyBytes + 1];
        var read = 0;
        int n;
        while (read < buffer.Length && (n = await Request.Body.ReadAsync(buffer.AsMemory(read), ct)) > 0) read += n;
        if (read > ClientLogText.MaxBodyBytes) return StatusCode(StatusCodes.Status413PayloadTooLarge);

        ClientErrorLogRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<ClientErrorLogRequest>(buffer.AsSpan(0, read), JsonOptions);
        }
        catch (JsonException)
        {
            request = null;
        }
        if (request is null) return Ok(ApiResponse<bool>.Ok(false, HttpContext.TraceIdentifier)); // not a report: nothing logged

        logger.LogError(
            "Client Error [{ClientTraceId}] at {ClientUrl} ({Context}) | {ErrorMessage} | {ClientStack}",
            ClientLogText.CleanTraceId(request.ClientTraceId),
            ClientLogText.CleanUrl(request.Url) ?? "unknown",
            ClientLogText.Clean(request.Context, ClientLogText.ContextMax) ?? "Unhandled",
            ClientLogText.Clean(request.Message, ClientLogText.MessageMax) ?? "Unknown client error",
            ClientLogText.CleanStack(request.StackTrace, ClientLogText.StackMax) ?? "No stack trace");

        return Ok(ApiResponse<bool>.Ok(true, HttpContext.TraceIdentifier));
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [HttpGet("ping")]
    [AllowAnonymous]
    public ActionResult<ApiResponse<DateTimeOffset>> Ping() =>
        Ok(ApiResponse<DateTimeOffset>.Ok(DateTimeOffset.UtcNow, HttpContext.TraceIdentifier));
}