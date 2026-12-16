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

    public static Task<HttpResponseMessage> GetMeAsync(this HttpClient http, string? token, string? extraQuery = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/session/me" + extraQuery);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http.SendAsync(request);
    }

    public static async Task<ApiResponse<T>> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(JsonSerializerOptions.Web))!;
}
