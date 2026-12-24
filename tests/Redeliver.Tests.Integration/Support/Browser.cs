using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Someone using Redeliver: sends what the page sends, and keeps the session cookie as a browser does.</summary>
public sealed class Browser(RedeliverApp app) : IDisposable
{
    private readonly HttpClient _client = app.CreateClient();

    public Task<Answer> SetUpAsync(string code, string username, string password) =>
        SendAsync(HttpMethod.Post, "/api/setup", new { code, username, password });

    public Task<Answer> ReadSetupAsync() => SendAsync(HttpMethod.Get, "/api/setup");

    public Task<Answer> SignInAsync(string username, string password) =>
        SendAsync(HttpMethod.Post, "/api/session", new { username, password });

    /// <summary>Asks who is signed in, which counts as using the session.</summary>
    public Task<Answer> ReadSessionAsync() => SendAsync(HttpMethod.Get, "/api/session");

    public Task<Answer> SignOutAsync() => SendAsync(HttpMethod.Delete, "/api/session");

    public Task<Answer> ChangePasswordAsync(string currentPassword, string newPassword) =>
        SendAsync(HttpMethod.Post, "/api/session/password", new { currentPassword, newPassword });

    public async Task<Answer> SendAsync(
        HttpMethod method, string path, object? body = null, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Content = body is null ? null : JsonContent.Create(body);
        foreach (var (name, value) in headers)
        {
            request.Headers.Add(name, value);
        }

        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        return new Answer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.Single() : null,
            response.Content.Headers);
    }

    public void Dispose() => _client.Dispose();
}

public sealed record Answer(HttpStatusCode Status, string Body, string? SetCookie, HttpContentHeaders ContentHeaders)
{
    /// <summary>What the page shows the user when a request is refused.</summary>
    public string? Detail => Read("detail");

    public string? Read(string property)
    {
        using var json = JsonDocument.Parse(Body);
        return json.RootElement.GetProperty(property).ToString();
    }
}
