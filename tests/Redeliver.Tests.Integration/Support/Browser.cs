using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;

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
        // Asks the app for its address only once it has started. It doesn't follow redirects, because some lead elsewhere.
        _ = app.Server;
        _client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = app.ClientOptions.BaseAddress,
            AllowAutoRedirect = false
        });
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

    /// <summary>Presses the button of single sign-on. The answer says where the browser goes.</summary>
    public Task<Answer> StartSingleSignOnAsync(string returnTo = "/") =>
        SendAsync(HttpMethod.Get, $"/api/single-sign-on?returnTo={Uri.EscapeDataString(returnTo)}");

    /// <summary>Opens an address of the app that another website sent the browser to.</summary>
    public Task<Answer> OpenAsync(Uri address) => SendAsync(HttpMethod.Get, address.PathAndQuery);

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
            response.Headers.TryGetValues("Set-Cookie", out var cookies)
                ? cookies.SingleOrDefault(cookie => cookie.StartsWith("redeliver-session=", StringComparison.Ordinal))
                : null,
            response.Headers.Location,
            response.Content.Headers);
    }
}

/// <summary>Of the cookies that an answer sets, this holds only the session's.</summary>
public sealed record Answer(
    HttpStatusCode Status, string Body, string? SetCookie, Uri? Location, HttpContentHeaders ContentHeaders)
{
    /// <summary>What the page shows the user when a request is refused.</summary>
    public string? Detail => Read("detail");

    public string? Read(string property)
    {
        using var json = JsonDocument.Parse(Body);
        return json.RootElement.GetProperty(property).ToString();
    }
}
