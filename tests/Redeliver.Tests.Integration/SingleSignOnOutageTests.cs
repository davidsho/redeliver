using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Redeliver.SingleSignOn;
using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Single sign-on when something it needs is missing. Each test has an app of its own.</summary>
public sealed class SingleSignOnOutageTests(IdentityProviderServer provider) : IClassFixture<IdentityProviderServer>
{
    private const string ClientId = "redeliver";
    private const string Unreachable = "http://127.0.0.1:1";
    private const string CheckCategory = "Redeliver.SingleSignOn.IdentityProviderCheck";

    [Fact]
    public async Task The_first_Admin_needs_the_setup_code_and_only_then_is_single_sign_on_offered()
    {
        await using var app = await StartAsync(provider.Address);
        using var browser = new Browser(app);
        var code = await app.ReadSetupCodeAsync();

        (await browser.ReadSetupAsync()).Read("offersSingleSignOn").ShouldBe("False");
        (await browser.StartSingleSignOnAsync("/failures")).Location!.OriginalString.ShouldBe("/failures");

        await SetUpAsync(browser, code);
        (await browser.ReadSetupAsync()).Read("offersSingleSignOn").ShouldBe("True");
        (await browser.StartSingleSignOnAsync("/failures")).Location!.OriginalString.ShouldStartWith(provider.Address);
    }

    [Fact]
    public async Task Without_its_settings_nothing_offers_single_sign_on()
    {
        await using var app = await RedeliverApp.StartNewAsync((await PostgresDatabase.CreateAsync()).ConnectionString);
        using var browser = new Browser(app);
        await SetUpAsync(browser, await app.ReadSetupCodeAsync());

        (await browser.ReadSetupAsync()).Read("offersSingleSignOn").ShouldBe("False");
        (await browser.StartSingleSignOnAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.SendAsync(HttpMethod.Get, "/api/single-sign-on/callback")).Status.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_provider_that_cannot_be_reached_only_stops_single_sign_on_and_is_logged_once()
    {
        await using var app = await StartAsync(Unreachable);
        using var browser = new Browser(app);
        await SetUpAsync(browser, await app.ReadSetupCodeAsync());

        for (var attempt = 0; attempt < 25; attempt++)
        {
            (await browser.StartSingleSignOnAsync("/audit")).Location!.OriginalString
                .ShouldBe("/audit#sign-in-problem=ProviderUnavailable");
        }

        (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status
            .ShouldBe(HttpStatusCode.OK, "the outage must not count as failed attempts");
        var logged = app.Log.Where(entry => entry.Category == CheckCategory).ShouldHaveSingleItem();
        logged.Level.ShouldBe(LogLevel.Warning);
        logged.Message.ShouldContain("Redeliver can't use the identity provider");
        logged.Exception.ShouldNotBeNull();
    }

    /// <summary>If this fails, the provider may stay stopped, and then the tests after it fail too.</summary>
    [Fact]
    public async Task A_provider_that_stops_gives_an_error_until_it_is_back()
    {
        await using var app = await StartAsync(provider.Address);
        await provider.RegisterAsync(ClientId, app.ClientOptions.BaseAddress);
        using var browser = new Browser(app);
        await SetUpAsync(browser, await app.ReadSetupCodeAsync());
        var person = new Person("1", "olivia", [AppWithSingleSignOn.Operators]);
        var answer = await GetAnswerAsync();

        await provider.StopAsync();
        (await browser.OpenAsync(answer)).Location!.OriginalString.ShouldBe("/#sign-in-problem=ProviderUnavailable");
        (await browser.StartSingleSignOnAsync()).Location!.OriginalString.ShouldBe("/#sign-in-problem=ProviderUnavailable");

        await provider.StartAsync();
        (await browser.OpenAsync(await GetAnswerAsync())).SetCookie.ShouldNotBeNull();

        async Task<Uri> GetAnswerAsync() =>
            await provider.SignInAsync((await browser.StartSingleSignOnAsync()).Location!, person);
    }

    /// <summary>As when the client secret has expired. The provider still answers at its other addresses.</summary>
    [Fact]
    public async Task A_provider_that_refuses_the_client_secret_only_stops_single_sign_on_and_is_logged_once()
    {
        await using var app = await StartAsync(provider.Address, clientId: "expired");
        await provider.RegisterAsync("expired", app.ClientOptions.BaseAddress, clientSecret: "another-client-secret");
        using var browser = new Browser(app);
        await SetUpAsync(browser, await app.ReadSetupCodeAsync());
        var person = new Person("1", "olivia", [AppWithSingleSignOn.Operators]);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var answer = await provider.SignInAsync((await browser.StartSingleSignOnAsync()).Location!, person);
            (await browser.OpenAsync(answer)).Location!.OriginalString.ShouldBe("/#sign-in-problem=ProviderUnavailable");
        }

        (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status
            .ShouldBe(HttpStatusCode.OK, "nobody at this address did anything wrong");
        var logged = app.Log.Where(entry => entry.Category == CheckCategory).ShouldHaveSingleItem();
        logged.Exception.ShouldNotBeNull().Message.ShouldContain("invalid_client");
    }

    [Fact]
    public async Task An_answer_that_comes_too_late_is_refused()
    {
        await using var app = await StartAsync(provider.Address, clientId: "late");
        await provider.RegisterAsync("late", app.ClientOptions.BaseAddress);
        using var browser = new Browser(app);
        await SetUpAsync(browser, await app.ReadSetupCodeAsync());
        var person = new Person("1", "olivia", [AppWithSingleSignOn.Operators]);

        (await OpenAfterAsync(TimeSpan.FromMinutes(14))).ShouldBe("/");
        (await OpenAfterAsync(TimeSpan.FromMinutes(15))).ShouldBe("/#sign-in-problem=AnswerRefused");

        async Task<string> OpenAfterAsync(TimeSpan time)
        {
            var answer = await provider.SignInAsync((await browser.StartSingleSignOnAsync()).Location!, person);
            app.Clock.Advance(time);
            return (await browser.OpenAsync(answer)).Location!.OriginalString;
        }
    }

    /// <summary>Even with everything logged, and whether the provider accepts the client's secret or not.</summary>
    [Theory]
    [InlineData("secrets", IdentityProviderServer.ClientSecret, "/")]
    [InlineData("other-secrets", "another-client-secret", "/#sign-in-problem=ProviderUnavailable")]
    public async Task No_token_or_secret_is_stored_or_logged_or_given_to_the_browser(
        string clientId, string registeredSecret, string expected)
    {
        var postgres = await PostgresDatabase.CreateAsync();
        using var exchanged = new RecordingHandler();
        await using var app = await RedeliverApp.StartNewAsync(
            postgres.ConnectionString,
            singleSignOn: AppWithSingleSignOn.VariablesFor(provider.Address, clientId),
            configure: builder => builder
                .UseSetting("Logging:LogLevel:Default", "Trace")
                .UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace")
                .ConfigureServices(services => services.Configure<OpenIdConnectOptions>(
                    SingleSignOnServices.SchemeName, options => options.BackchannelHttpHandler = exchanged)));
        await provider.RegisterAsync(clientId, app.ClientOptions.BaseAddress, registeredSecret);
        using var browser = new Browser(app);
        await SetUpAsync(browser, await app.ReadSetupCodeAsync());

        var start = await browser.StartSingleSignOnAsync();
        var answer = await browser.OpenAsync(
            await provider.SignInAsync(start.Location!, new Person("1", "olivia", [AppWithSingleSignOn.Operators])));

        answer.Location!.OriginalString.ShouldBe(expected);
        string[] secrets = [IdentityProviderServer.ClientSecret, .. exchanged.FindTokens()];
        secrets.Length.ShouldBe(expected == "/" ? 3 : 1, "the ID token and the access token should have been recorded");
        var log = string.Join('\n', app.Log.Select(entry =>
            $"{entry.Message} {string.Join(' ', entry.StructuredState ?? [])} {entry.Exception}"));
        log.ShouldContain("/api/single-sign-on/callback", customMessage: "requests should be logged");
        var stored = await postgres.DumpAsync();
        stored.ShouldContain(AppWithAdmin.Admin);
        foreach (var secret in secrets)
        {
            log.ShouldNotContain(secret);
            stored.ShouldNotContain(secret);
            $"{start.Location} {answer.SetCookie} {answer.Body}".ShouldNotContain(secret);
        }
    }

    private static async Task<RedeliverApp> StartAsync(
        string authority, string clientId = ClientId) =>
        await RedeliverApp.StartNewAsync(
            (await PostgresDatabase.CreateAsync()).ConnectionString,
            singleSignOn: AppWithSingleSignOn.VariablesFor(authority, clientId));

    private static async Task SetUpAsync(Browser browser, string code) =>
        (await browser.SetUpAsync(code, AppWithAdmin.Admin, AppWithAdmin.Password)).Status
            .ShouldBe(HttpStatusCode.NoContent);

    /// <summary>Remembers what the provider answered to the app itself.</summary>
    private sealed class RecordingHandler() : DelegatingHandler(new HttpClientHandler())
    {
        private readonly ConcurrentQueue<string> _answers = new();

        public IEnumerable<string> FindTokens() =>
            _answers.SelectMany(answer => Regex.Matches(answer, "\"(?:id|access)_token\":\"([^\"]+)\""))
                .Select(match => match.Groups[1].Value);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = await base.SendAsync(request, cancellationToken);
            _answers.Enqueue(await answer.Content.ReadAsStringAsync(cancellationToken));
            return answer;
        }
    }
}
