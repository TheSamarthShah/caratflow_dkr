using System.Buffers.Text;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CaratFlow.Api.Common.Clients;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Core.Auth;
using CaratFlow.Api.Tests.Infrastructure;
using Dapper;
using Microsoft.Extensions.DependencyInjection;

namespace CaratFlow.Api.Tests;

/// <summary>A token decides the database, and nothing else in the request can change that.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class ClientIsolationTests(PostgresFixture db)
{
    private readonly HttpClient _http = db.App.CreateClient();

    [Fact]
    public async Task Token_for_client_A_opens_only_client_A_database()
    {
        var loginA = await _http.LoginAsync(db.ClientA);
        var loginB = await _http.LoginAsync(db.ClientB);

        var meA = (await (await _http.GetMeAsync(loginA.AccessToken)).ReadAsync<SessionInfo>()).Data!;
        var meB = (await (await _http.GetMeAsync(loginB.AccessToken)).ReadAsync<SessionInfo>()).Data!;

        Assert.Equal(db.ClientA.DbName, meA.DatabaseName);
        Assert.Equal(db.ClientA.Id, meA.ClientId);
        Assert.Equal(db.ClientA.UserId, meA.UserId);
        Assert.Equal(db.ClientA.HomeBranchId, meA.BranchId);

        Assert.Equal(db.ClientB.DbName, meB.DatabaseName);
        Assert.Equal(db.ClientB.Id, meB.ClientId);
    }

    [Fact]
    public async Task Client_id_in_headers_or_query_is_ignored()
    {
        var loginA = await _http.LoginAsync(db.ClientA);

        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/session/me?cid={db.ClientB.Id}&clientId={db.ClientB.Id}");
        request.Headers.Authorization = new("Bearer", loginA.AccessToken);
        request.Headers.Add("X-Client-Id", db.ClientB.Id.ToString());
        request.Headers.Add("X-Client-Code", db.ClientB.Code);

        var me = (await (await _http.SendAsync(request)).ReadAsync<SessionInfo>()).Data!;
        Assert.Equal(db.ClientA.DbName, me.DatabaseName);
    }

    [Fact]
    public async Task Token_edited_to_point_at_client_B_is_rejected()
    {
        var loginA = await _http.LoginAsync(db.ClientA);

        // Change the cid claim to client B but keep A's signature: the signature no longer matches.
        var parts = loginA.AccessToken.Split('.');
        var payload = JsonNode.Parse(Base64Url.DecodeFromChars(parts[1]))!;
        payload[ClientClaims.ClientId] = db.ClientB.Id.ToString();
        parts[1] = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload.ToJsonString()));

        var response = await _http.GetMeAsync(string.Join('.', parts));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(MessageCodes.Unauthorized, (await response.ReadAsync<object>()).Messages.Single().Code);
    }

    [Fact]
    public async Task Request_without_token_is_rejected()
    {
        var response = await _http.GetMeAsync(token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Suspended_client_gets_403_on_existing_token_and_on_login()
    {
        var login = await _http.LoginAsync(db.ClientC);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetMeAsync(login.AccessToken)).StatusCode);

        await SetStatusAsync(db.ClientC, ClientStatus.Suspended);
        try
        {
            var me = await _http.GetMeAsync(login.AccessToken);
            Assert.Equal(HttpStatusCode.Forbidden, me.StatusCode);
            Assert.Equal(MessageCodes.ClientSuspended, (await me.ReadAsync<object>()).Messages.Single().Code);

            var relogin = await _http.PostLoginAsync(db.ClientC.Code, db.ClientC.LoginName, db.ClientC.Password);
            Assert.Equal(HttpStatusCode.Forbidden, relogin.StatusCode);
        }
        finally
        {
            await SetStatusAsync(db.ClientC, ClientStatus.Active);
        }
    }

    [Theory]
    [InlineData("CLA", "cashier", "wrong-password")]
    [InlineData("CLA", "nobody", PostgresFixture.Password)]
    [InlineData("NOPE", "cashier", PostgresFixture.Password)]
    public async Task Bad_credentials_all_get_the_same_401(string clientCode, string loginName, string password)
    {
        var response = await _http.PostLoginAsync(clientCode, loginName, password);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(MessageCodes.LoginFailed, (await response.ReadAsync<object>()).Messages.Single().Code);
    }

    [Fact]
    public async Task Login_codes_are_case_insensitive()
    {
        var response = await _http.PostLoginAsync(db.ClientA.Code.ToLowerInvariant(), "CASHIER", db.ClientA.Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task User_may_pick_any_active_branch_but_not_an_unknown_one()
    {
        var other = await _http.LoginAsync(db.ClientA, branchId: db.ClientA.OtherBranchId);
        var me = (await (await _http.GetMeAsync(other.AccessToken)).ReadAsync<SessionInfo>()).Data!;
        Assert.Equal(db.ClientA.OtherBranchId, me.BranchId);

        var unknown = await _http.PostLoginAsync(db.ClientA.Code, db.ClientA.LoginName, db.ClientA.Password, branchId: 999_999);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal(MessageCodes.BranchNotAvailable, (await unknown.ReadAsync<object>()).Messages.Single().Code);
    }

    private async Task SetStatusAsync(TestClient client, string status)
    {
        await using (var conn = db.OpenControl())
        {
            await conn.ExecuteAsync("UPDATE control.client SET status = @Status WHERE id = @Id", new { Status = status, client.Id });
        }
        // What an admin "suspend" action will do; otherwise it takes effect within ClientDirectory.CacheFor.
        db.App.Services.GetRequiredService<ClientDirectory>().Invalidate(client.Id);
    }
}
