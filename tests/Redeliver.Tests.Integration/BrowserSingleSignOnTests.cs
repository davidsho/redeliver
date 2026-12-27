using Microsoft.Playwright;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

using static Microsoft.Playwright.Assertions;

namespace Redeliver.Tests.Integration;

/// <summary>Single sign-on in a real browser, with a real identity provider on another site.</summary>
public sealed class BrowserSingleSignOnTests(ListeningAppWithSingleSignOn fixture)
    : IClassFixture<ListeningAppWithSingleSignOn>
{
    [Fact]
    public async Task Someone_arrives_at_the_link_they_opened_and_the_browser_stores_nothing_for_scripts()
    {
        var id = await fixture.AddFailureAsync("LINKED", "LINKED.this");
        await fixture.AddFailureAsync("LINKED", "LINKED.newer");

        await RealBrowser.RunAsync(fixture.Address, async browser =>
        {
            var page = browser.Page;
            await PlayCompanyAsync(page, new Person("1", "olivia", [AppWithSingleSignOn.Operators]));
            await browser.OpenSignedOutAsync($"/failures/{id}?stream=LINKED");
            await SignInAsync(page);

            await Expect(browser.Subject).ToHaveTextAsync("LINKED.this");
            await Expect(page.GetByText("olivia (operator)")).ToBeVisibleAsync();
            await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Change password" })).ToHaveCountAsync(0);
            page.Url.ShouldBe(new Uri(fixture.Address, $"/failures/{id}?stream=LINKED").ToString());
            (await page.EvaluateAsync<string>("document.cookie + JSON.stringify([localStorage, sessionStorage])"))
                .ShouldBe("[{},{}]");
        });
    }

    [Fact]
    public async Task Someone_without_a_role_is_told_to_ask_their_administrator()
    {
        await RealBrowser.RunAsync(fixture.Address, async browser =>
        {
            var page = browser.Page;
            await PlayCompanyAsync(page, new Person("2", "nobody", []));
            await browser.OpenSignedOutAsync("/audit");
            await browser.ArriveSignedOutAsync(() => SignInAsync(page));

            await Expect(page.GetByText("Ask your administrator to give it a role")).ToBeVisibleAsync();
            await Expect(browser.Button("Sign in")).ToBeVisibleAsync();
            page.Url.ShouldBe(new Uri(fixture.Address, "/audit").ToString());
        });
    }

    private static async Task SignInAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Link, new() { Name = "Single sign-on" }).ClickAsync();
        foreach (var companyPage in new[] { "/login", "/consent" })
        {
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = companyPage })).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = "Continue" }).ClickAsync();
        }
    }

    /// <summary>Answers for the company's own pages, where someone signs in, and then agrees to tell Redeliver who they are.</summary>
    private async Task PlayCompanyAsync(IPage page, Person person) =>
        await page.RouteAsync($"{IdentityProviderServer.LoginPage}/**", async route =>
        {
            var address = new Uri(route.Request.Url);
            var next = await fixture.Provider.AnswerPageAsync(address, person);
            await route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "text/html",
                Body = $"""<link rel="icon" href="data:,"><h1>{address.AbsolutePath}</h1><a href="{next}">Continue</a>"""
            });
        });
}
