using System.Text.Json;
using CaratFlow.Api.Common.Middleware;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace CaratFlow.Api.Tests;

/// <summary>What a user reads when the server fails in a way no feature expected (GlobalExceptionHandler + seeds).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class GeneralMessageTests(PostgresFixture db)
{
    private const string TraceId = "0HNTRACE:00000001";

    private async Task<(int Status, string Code, string Text)> Answer(Exception exception)
    {
        using var scope = db.App.Services.CreateScope();
        var handler = new GlobalExceptionHandler(
            scope.ServiceProvider.GetRequiredService<MessageService>(), NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext { TraceIdentifier = TraceId, RequestServices = scope.ServiceProvider };
        using var body = new MemoryStream();
        context.Response.Body = body;
        await handler.TryHandleAsync(context, exception, CancellationToken.None);
        using var json = JsonDocument.Parse(body.ToArray());
        var message = json.RootElement.GetProperty("messages")[0];
        return (context.Response.StatusCode, message.GetProperty("code").GetString()!, message.GetProperty("text").GetString()!);
    }

    private static PostgresException Violation(string sqlState) => new(
        "violates a constraint", "ERROR", "ERROR", sqlState, tableName: "parties", constraintName: "uq_parties_code");

    [Fact]
    public async Task An_unexpected_error_shows_the_trace_id_and_nothing_of_the_error()
    {
        var (status, code, text) = await Answer(new InvalidOperationException("secret detail"));
        Assert.Equal((500, "INTERNAL_ERROR"), (status, code));
        Assert.Contains(TraceId, text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("{{", text);
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation, "DUPLICATE_RECORD")]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, "RECORD_IN_USE")]
    public async Task A_constraint_error_is_said_in_plain_words(string sqlState, string expected)
    {
        var (status, code, text) = await Answer(Violation(sqlState));
        Assert.Equal((409, expected), (status, code));
        Assert.NotEqual(expected, text);
        Assert.DoesNotContain("parties", text);
        Assert.DoesNotContain("uq_", text);
        Assert.DoesNotContain("{{", text);
    }
}
