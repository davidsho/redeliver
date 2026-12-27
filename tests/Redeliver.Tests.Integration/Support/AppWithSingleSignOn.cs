using System.Net;

using Shouldly;

namespace Redeliver.Tests.Integration.Support;

/// <summary>An app with an Admin, where people can also sign in through an identity provider.</summary>
public class AppWithSingleSignOn : AppWithAdmin
{
    /// <summary>What the provider calls the group of each role. Viewers have two.</summary>
    public const string Viewers = "Support Team";
    public const string OtherViewers = "interns";
    public const string Operators = "on-call";
    public const string Publishers = "developers";
    public const string Admins = "platform";

    private const string ClientId = "redeliver";

    public IdentityProviderServer Provider { get; } = new();

    public static SingleSignOnVariables VariablesFor(string authority, string clientId) =>
        new(
            authority, clientId, IdentityProviderServer.ClientSecret,
            Viewer: $"{Viewers}, {OtherViewers}", Operator: Operators, Publisher: Publishers, Admin: Admins);

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await Provider.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Signs in through the provider, from the button until the browser is back at a page.</summary>
    public async Task<Answer> SignInAsync(Browser browser, Person person, string returnTo = "/") =>
        await browser.OpenAsync(await GetAnswerAsync(browser, person, returnTo));

    /// <summary>Does the same, up to the address with the provider's answer.</summary>
    public async Task<Uri> GetAnswerAsync(Browser browser, Person person, string returnTo = "/")
    {
        var start = await browser.StartSingleSignOnAsync(returnTo);
        start.Status.ShouldBe(HttpStatusCode.Redirect, start.Body);
        return await Provider.SignInAsync(start.Location!, person);
    }

    protected override async Task<SingleSignOnVariables?> SetUpProviderAsync()
    {
        await Provider.InitializeAsync();
        return VariablesFor(Provider.Address, ClientId);
    }

    protected override Task CompleteAsync() => Provider.RegisterAsync(ClientId, App.ClientOptions.BaseAddress);
}

/// <summary>The same app, where a real browser can reach it.</summary>
public sealed class ListeningAppWithSingleSignOn : AppWithSingleSignOn
{
    public Uri Address { get; private set; } = null!;

    protected override void Prepare(RedeliverApp app) => Address = app.Listen();
}
