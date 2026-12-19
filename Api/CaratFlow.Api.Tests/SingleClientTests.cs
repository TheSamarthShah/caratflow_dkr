using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace CaratFlow.Api.Tests;

/// <summary>
/// D13: one capsule per client. With <c>Client:Code</c> set, sign-in needs no client code, another client's
/// code is refused, and tokens of any other client are rejected, including a token from a different capsule
/// whose client happens to have the same id.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SingleClientTests(PostgresFixture db) : IAsyncLifetime
{
    private CaratFlowApp _single = null!;
    private HttpClient _http = null!;

    public Task InitializeAsync()
    {
        _single = new CaratFlowApp(db.AppControlConnectionString, db.AppClientTemplate, singleClientCode: db.ClientA.Code.ToLowerInvariant());
        _http = _single.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _single.DisposeAsync();

    private Task<HttpResponseMessage> Login(string? clientCode, TestClient creds) =>
        _http.PostAsJsonAsync("/api/auth/login", new { clientCode, loginName = creds.LoginName, password = creds.Password });

    private async Task<HttpStatusCode> Me(HttpClient http, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/session/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await http.SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task Sign_in_needs_no_client_code_and_the_form_is_told_so()
    {
        var options = (await (await _http.GetAsync("/api/auth/options")).ReadAsync<SignInOptions>()).Data!;
        Assert.False(options.ClientCodeRequired);
        var shared = (await (await db.App.CreateClient().GetAsync("/api/auth/options")).ReadAsync<SignInOptions>()).Data!;
        Assert.True(shared.ClientCodeRequired); // no Client:Code = every client signs in with its code

        var noCode = await Login(null, db.ClientA);
        Assert.Equal(HttpStatusCode.OK, noCode.StatusCode);
        var session = (await noCode.ReadAsync<LoginResponse>()).Data!;
        Assert.Equal(db.ClientA.Code, session.ClientCode);
        Assert.Equal(HttpStatusCode.OK, await Me(_http, session.AccessToken));

        Assert.Equal(HttpStatusCode.OK, (await Login(db.ClientA.Code, db.ClientA)).StatusCode); // its own code is fine
    }

    [Fact]
    public async Task Another_clients_code_is_refused_even_with_its_correct_password()
    {
        var other = await Login(db.ClientB.Code, db.ClientB);
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
        Assert.Equal(MessageCodes.LoginFailed, (await other.ReadAsync<object>()).Messages[0].Code);
    }

    [Fact]
    public async Task A_token_of_another_client_is_rejected()
    {
        // Issued by the shared host (same signing key, same control DB) for client B.
        var tokenB = (await db.App.CreateClient().LoginAsync(db.ClientB)).AccessToken;
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(_http, tokenB));
    }

    [Fact]
    public async Task A_token_from_another_capsule_with_the_same_client_id_is_rejected()
    {
        // Another capsule's control DB also has a client with this id, but a different code. Same signing key:
        // the signature passes, so only the code claim can tell the two apart.
        var tokens = _single.Services.GetRequiredService<JwtTokenService>();
        var (forged, _) = tokens.Issue(db.ClientA.Id, "OTHERCAPSULE", db.ClientA.UserId, db.ClientA.HomeBranchId);
        Assert.Equal(HttpStatusCode.Unauthorized, await Me(_http, forged));

        var (genuine, _) = tokens.Issue(db.ClientA.Id, db.ClientA.Code, db.ClientA.UserId, db.ClientA.HomeBranchId);
        Assert.Equal(HttpStatusCode.OK, await Me(_http, genuine));
    }
}
