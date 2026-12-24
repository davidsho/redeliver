using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// Someone using Redeliver: sends what the page sends, and keeps the session cookie as a browser does. Each has an
/// address of its own unless the test gives one, so that the failed sign-ins of one test don't limit another.
/// </summary>
public sealed class Browser : IDisposable
{
    private static int _addressesUsed;

    private readonly HttpClient _client;

    public Browser(RedeliverApp app, string? address = null)
    {
        Address = address ?? NextAddress();
        _client = app.CreateClient();
        _client.DefaultRequestHeaders.Add(CallerAddress.Header, Address);
    }

    public string Address { get; }

    public Task<Answer> SetUpAsync(string code, string username, string password) =>
        SendAsync(HttpMethod.Post, "/api/setup", new { code, username, password });

    public Task<Answer> ReadSetupAsync() => SendAsync(HttpMethod.Get, "/api/setup");

    public Task<Answer> SignInAsync(string username, string password) =>
        SendAsync(HttpMethod.Post, "/api/session", new { username, password });

    /// <summary>Abandons the sign-in when the token is cancelled, as when the user closes the page.</summary>
    public Task<Answer> SignInUntilAsync(string username, string password, CancellationToken abandoned) =>
        SendUntilAsync(HttpMethod.Post, "/api/session", new { username, password }, [], abandoned);

    /// <summary>Asks who is signed in, which counts as using the session.</summary>
    public Task<Answer> ReadSessionAsync() => SendAsync(HttpMethod.Get, "/api/session");

    public Task<Answer> SignOutAsync() => SendAsync(HttpMethod.Delete, "/api/session");

    public Task<Answer> ChangePasswordAsync(string currentPassword, string newPassword) =>
        SendAsync(HttpMethod.Post, "/api/session/password", new { currentPassword, newPassword });

    public Task<Answer> SendAsync(
        HttpMethod method, string path, object? body = null, params (string Name, string Value)[] headers) =>
        SendUntilAsync(method, path, body, headers, TestContext.Current.CancellationToken);

    public void Dispose() => _client.Dispose();

    private static string NextAddress()
    {
        var number = Interlocked.Increment(ref _addressesUsed);
        return $"10.{number >> 16 & 255}.{number >> 8 & 255}.{number & 255}";
    }

    private async Task<Answer> SendUntilAsync(
        HttpMethod method,
        string path,
        object? body,
        (string Name, string Value)[] headers,
        CancellationToken abandoned)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Content = body is null ? null : JsonContent.Create(body);
        foreach (var (name, value) in headers)
        {
            request.Headers.Add(name, value);
        }

        using var response = await _client.SendAsync(request, abandoned);
        return new Answer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(abandoned),
            response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.Single() : null,
            response.Content.Headers);
    }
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
