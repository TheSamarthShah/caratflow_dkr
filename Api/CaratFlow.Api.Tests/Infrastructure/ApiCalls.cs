using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Core.Auth;

namespace CaratFlow.Api.Tests.Infrastructure;

public static class ApiCalls
{
    public static Task<HttpResponseMessage> PostLoginAsync(
        this HttpClient http, string clientCode, string loginName, string password, long? branchId = null) =>
        http.PostAsJsonAsync("/api/auth/login", new LoginRequest(clientCode, loginName, password, branchId));

    public static async Task<LoginResponse> LoginAsync(this HttpClient http, TestClient client, long? branchId = null)
    {
        var response = await http.PostLoginAsync(client.Code, client.LoginName, client.Password, branchId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadAsync<LoginResponse>()).Data!;
    }

    /// <summary>Signs in as another login of the same client (see <see cref="RoleLogins"/>).</summary>
    public static async Task<LoginResponse> LoginAsAsync(this HttpClient http, TestClient client, string loginName)
    {
        var response = await http.PostLoginAsync(client.Code, loginName, client.Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadAsync<LoginResponse>()).Data!;
    }

    /// <summary>Sign-in as from a given address: <paramref name="remoteIp"/> is the TCP peer,
    /// <paramref name="forwardedFor"/> what that peer claims in X-Forwarded-For.</summary>
    public static Task<HttpResponseMessage> PostLoginFromAsync(
        this HttpClient http, string clientCode, string loginName, string password, string remoteIp, string? forwardedFor = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(clientCode, loginName, password)),
        };
        request.Headers.Add(CaratFlowApp.RemoteIpHeader, remoteIp);
        if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);
        return http.SendAsync(request);
    }

    /// <summary>POST /api/auth/{action} (refresh | logout) with the refresh cookie set by hand.</summary>
    public static Task<HttpResponseMessage> PostAuthCookieAsync(
        this HttpClient http, string action, string? refreshToken, bool withHeader = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/auth/{action}");
        if (refreshToken is not null) request.Headers.Add("Cookie", $"{RefreshTokenService.CookieName}={refreshToken}");
        if (withHeader) request.Headers.Add(AuthController.RefreshHeader, "1");
        return http.SendAsync(request);
    }

    /// <summary>The refresh token a response set, or null when it set none (a deletion counts as none).</summary>
    public static string? RefreshCookie(this HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Select(v => v.Split(';')[0])
                .Where(v => v.StartsWith(RefreshTokenService.CookieName + "=", StringComparison.Ordinal))
                .Select(v => v[(RefreshTokenService.CookieName.Length + 1)..])
                .FirstOrDefault(v => v.Length > 0)
            : null;

    public static Task<HttpResponseMessage> GetMeAsync(this HttpClient http, string? token, string? extraQuery = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/session/me" + extraQuery);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http.SendAsync(request);
    }

    /// <summary>Authenticated JSON call (POST by default) with the web (camelCase) serializer the UI uses.</summary>
    public static Task<HttpResponseMessage> SendJsonAsync(
        this HttpClient http, string path, object? body, string token, HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        if (body is not null) request.Content = JsonContent.Create(body, options: JsonSerializerOptions.Web);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http.SendAsync(request);
    }

    public static async Task<ApiResponse<T>> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(JsonSerializerOptions.Web))!;
}
