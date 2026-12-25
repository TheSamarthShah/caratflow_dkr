using System.Net;
using System.Net.Http.Json;
using CaratFlow.Api.Common.Services;
using CaratFlow.Api.Tests.Infrastructure;

namespace CaratFlow.Api.Tests;

/// <summary>
/// POST api/common/client-log stays open (the sign-in page reports its errors too), so it is kept small: a body limit,
/// a limit per address, short fields, one line per entry, and nothing secret or personal written to the log.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ClientLogTests(PostgresFixture db) : IAsyncLifetime
{
    private CaratFlowApp _app = null!;
    private HttpClient _http = null!;

    public Task InitializeAsync()
    {
        _app = db.CreateClockedApp(TimeProvider.System); // its own host: its own per-address counters
        _http = _app.CreateHttpsClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static string NewIp() => $"198.19.{Random.Shared.Next(0, 255)}.{Random.Shared.Next(1, 254)}";

    private Task<HttpResponseMessage> SendAsync(object body, string ip)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/common/client-log") { Content = JsonContent.Create(body) };
        request.Headers.Add(CaratFlowApp.RemoteIpHeader, ip);
        return _http.SendAsync(request);
    }

    [Fact]
    public async Task A_small_report_is_taken_without_sign_in()
    {
        var response = await SendAsync(new { message = "x is undefined", url = "/sales/bill" }, NewIp());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_large_body_is_refused()
    {
        var response = await SendAsync(new { message = new string('a', ClientLogText.MaxBodyBytes + 1) }, NewIp());
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task One_address_may_send_only_so_many_reports_a_minute()
    {
        var ip = NewIp();
        for (var i = 0; i < ClientLogText.PerAddressPerMinute; i++)
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(new { message = $"error {i}" }, ip)).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SendAsync(new { message = "one more" }, ip)).StatusCode);
        // Another address is not affected.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(new { message = "elsewhere" }, NewIp())).StatusCode);
    }

    [Fact]
    public void Line_breaks_and_control_characters_never_reach_the_log_line()
    {
        var clean = ClientLogText.Clean("first\r\nERROR|Fake entry\u001b[31m\ttab\u2028sep", 500)!;
        Assert.DoesNotContain('\r', clean);
        Assert.DoesNotContain('\n', clean);
        Assert.DoesNotContain('\u001b', clean);
        Assert.DoesNotContain('\t', clean);
        Assert.DoesNotContain('\u2028', clean);
        Assert.StartsWith("first ERROR|Fake entry", clean);
    }

    [Fact]
    public void A_stack_keeps_its_lines_but_each_is_cleaned()
    {
        var stack = ClientLogText.CleanStack("at a (main-ABC.js:1:123456)\r\nat b\u001b (chunk.js:2:3)", 2000)!;
        Assert.Equal("at a (main-ABC.js:1:123456) | at b  (chunk.js:2:3)", stack);
        Assert.DoesNotContain('\n', stack);
        Assert.DoesNotContain('\u001b', stack);
        Assert.Contains("main-ABC.js:1:123456", stack); // positions in a script stay readable
    }

    [Fact]
    public void Fields_are_cut_short()
    {
        Assert.True(ClientLogText.Clean(new string('m', 5000), ClientLogText.MessageMax)!.Length <= ClientLogText.MessageMax + 20);
    }

    [Theory]
    [InlineData("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl here", "eyJ")]
    [InlineData("Authorization: Bearer abc.def-ghi", "abc.def-ghi")]
    [InlineData("pan ABCDE1234F of the buyer", "ABCDE1234F")]
    [InlineData("phone 98765 43210 typed", "43210")]
    [InlineData("aadhaar 1234 5678 9012", "9012")]
    [InlineData("mail ravi.kumar@example.com", "ravi.kumar")]
    [InlineData("{\"password\":\"Secret#123\"}", "Secret#123")]
    [InlineData("refreshToken=Zm9vYmFy", "Zm9vYmFy")]
    public void Secrets_and_personal_data_are_masked(string text, string mustNotRemain)
    {
        var clean = ClientLogText.Clean(text, 500)!;
        Assert.DoesNotContain(mustNotRemain, clean);
        Assert.Contains("[hidden]", clean);
    }

    [Fact]
    public void The_address_loses_its_query_and_fragment()
    {
        Assert.Equal("/sales/bill/42", ClientLogText.CleanUrl("/sales/bill/42?customer=Ravi%20Kumar#line3"));
        Assert.Equal("https://shop.example/stock", ClientLogText.CleanUrl("https://shop.example/stock?q=9876543210"));
    }

    [Fact]
    public void A_trace_id_keeps_only_letters_digits_and_dashes()
    {
        Assert.Equal("CF-UI-1A2Bxx", ClientLogText.CleanTraceId("CF-UI-1A2B\r\nxx"));
        Assert.Equal("CF-UI-UNKNOWN", ClientLogText.CleanTraceId("\r\n"));
    }
}
