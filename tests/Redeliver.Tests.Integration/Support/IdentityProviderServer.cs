using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// A real OpenID Connect provider, Ory Hydra, in a container of its own. It leaves asking for a password to a page of the
/// company's, which the tests play, and so each sign-in can say what it needs about the person.
/// </summary>
/// <remarks>
/// Its database, SQLite, can't handle sign-ins at the same moment. So a class of tests, which run one by one, has a
/// provider of its own. Stopping it stops the process inside the container, for the reason given in
/// <see cref="NatsServer"/>.
/// </remarks>
public sealed class IdentityProviderServer : IAsyncLifetime
{
    public const string ClientSecret = "client-secret-not-to-be-logged";

    /// <summary>The company's page, which only exists in the tests.</summary>
    public const string LoginPage = "http://login.company.test";

    private const int Port = 4444;
    private const int AdminPort = 4445;
    private const string IssuerPath = "/tmp/issuer";

    /// <summary>Runs Hydra for as long as the file with its address exists.</summary>
    private const string RunWhileWanted =
        $"hydra migrate sql up -e --yes; while true; do [ -f {IssuerPath} ] "
        + $"&& URLS_SELF_ISSUER=$(cat {IssuerPath}) hydra serve all --dev; sleep 0.1; done";

    private readonly IContainer _container = new ContainerBuilder("oryd/hydra:v26.2.0")
        .WithEnvironment("DSN", "sqlite:///tmp/hydra.sqlite?_fk=true")
        .WithEnvironment("SECRETS_SYSTEM", "only-for-these-tests")
        .WithEnvironment("URLS_LOGIN", $"{LoginPage}/login")
        .WithEnvironment("URLS_CONSENT", $"{LoginPage}/consent")
        .WithEntrypoint("sh", "-c", RunWhileWanted)
        .WithPortBinding(Port, assignRandomHostPort: true)
        .WithPortBinding(AdminPort, assignRandomHostPort: true)
        .Build();

    /// <summary>What OIDC_AUTHORITY is set to.</summary>
    public string Address => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(Port)}";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private string Admin => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(AdminPort)}/admin";

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync(Cancellation);
        await StartAsync();
    }

    public async Task StartAsync()
    {
        await RunAsync($"echo {Address} > {IssuerPath}.new && mv {IssuerPath}.new {IssuerPath}");
        using var client = new HttpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (!await AnswersAsync(client, timeout.Token))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }

    public Task StopAsync() => RunAsync($"rm {IssuerPath}; pkill hydra; while pgrep hydra; do sleep 0.1; done");

    /// <summary>What an administrator does in the provider before turning on single sign-on, for one app.</summary>
    public async Task RegisterAsync(string clientId, Uri app, string clientSecret = ClientSecret)
    {
        using var client = new HttpClient();
        using var answer = await client.PostAsJsonAsync(
            $"{Admin}/clients",
            new
            {
                client_id = clientId,
                client_secret = clientSecret,
                // What ASP.NET Core sends.
                token_endpoint_auth_method = "client_secret_post",
                redirect_uris = new[] { new Uri(app, "/api/single-sign-on/callback").ToString() },
                scope = "openid profile"
            },
            Cancellation);
        answer.StatusCode.ShouldBe(HttpStatusCode.Created, await answer.Content.ReadAsStringAsync(Cancellation));
    }

    /// <summary>
    /// Follows a browser from the address that the app sent it to, through the company's page, and returns the address
    /// with the provider's answer, where it sends the browser next.
    /// </summary>
    public async Task<Uri> SignInAsync(Uri address, Person person)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var browser = new HttpClient(handler);
        var next = await FollowAsync(browser, address);
        while (next.ToString().StartsWith(LoginPage, StringComparison.Ordinal))
        {
            next = await FollowAsync(browser, await AnswerPageAsync(next, person));
        }

        return next;
    }

    /// <summary>What the company's page does once someone has signed in there. Returns where it sends the browser.</summary>
    public async Task<Uri> AnswerPageAsync(Uri page, Person person)
    {
        var query = HttpUtility.ParseQueryString(page.Query);
        return page.AbsolutePath == "/login"
            ? await AcceptAsync("login", query["login_challenge"]!, new JsonObject { ["subject"] = person.Id })
            : await AcceptAsync(
                "consent",
                query["consent_challenge"]!,
                new JsonObject
                {
                    ["grant_scope"] = new JsonArray("openid", "profile"),
                    ["session"] = new JsonObject { ["id_token"] = person.ToClaims() }
                });
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static async Task<Uri> FollowAsync(HttpClient browser, Uri address)
    {
        using var answer = await browser.GetAsync(address, Cancellation);
        return answer.Headers.Location
            ?? throw new InvalidOperationException($"The provider sent the browser nowhere: {answer.StatusCode}");
    }

    private async Task<Uri> AcceptAsync(string kind, string challenge, JsonObject body)
    {
        using var client = new HttpClient();
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var answer = await client.PutAsync(
            $"{Admin}/oauth2/auth/requests/{kind}/accept?{kind}_challenge={Uri.EscapeDataString(challenge)}", content, Cancellation);
        var text = await answer.Content.ReadAsStringAsync(Cancellation);
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        return new Uri(JsonNode.Parse(text)!["redirect_to"]!.GetValue<string>());
    }

    private async Task<bool> AnswersAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var answers = false;
        try
        {
            using var answer = await client.GetAsync($"{Address}/.well-known/jwks.json", cancellationToken);
            answers = answer.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            // Not yet.
        }

        return answers;
    }

    private async Task RunAsync(string command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await _container.ExecAsync(["sh", "-c", command], timeout.Token);
        result.ExitCode.ShouldBe(0, $"'{command}' failed in the provider's container: {result.Stderr}");
    }
}

/// <summary>Someone at the company, as the provider knows them. The claims are what else it says about them.</summary>
public sealed record Person(string Id, string Name, string[] Roles, JsonObject? Claims = null)
{
    public JsonObject ToClaims()
    {
        var claims = Claims?.DeepClone().AsObject() ?? [];
        claims["preferred_username"] = Name;
        claims["roles"] ??= new JsonArray([.. Roles.Select(role => JsonValue.Create(role))]);
        return claims;
    }
}
