using System.Text.RegularExpressions;

using Microsoft.Playwright;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

using static Microsoft.Playwright.Assertions;

namespace Redeliver.Tests.Integration;

/// <summary>What only a real browser can show. The tests share one app.</summary>
public sealed class BrowserPageTests(ListeningAppWithAdmin fixture) : IClassFixture<ListeningAppWithAdmin>
{
    [Fact]
    public async Task A_Viewer_finds_no_button_to_replay_or_discard()
    {
        await fixture.AddUserAsync("viewer", "Viewer");
        var id = await fixture.AddFailureAsync("VIEWED", "VIEWED.a");
        var changes = new PageGetByRoleOptions { NameRegex = new Regex("^(Replay|Discard)") };

        // An Admin finds both, which shows that the Viewer's test looks for the right buttons.
        await RealBrowser.RunAsync(fixture.Address, async browser =>
        {
            await OpenAsync(browser, id, AppWithAdmin.Admin);
            await Expect(browser.Page.GetByRole(AriaRole.Button, changes)).ToHaveCountAsync(2);
        });
        await RealBrowser.RunAsync(fixture.Address, async browser =>
        {
            await OpenAsync(browser, id, "viewer");
            await Expect(browser.Page.GetByRole(AriaRole.Button, changes)).ToHaveCountAsync(0);
        });
    }

    [Fact]
    public async Task An_Operator_replays_all_that_match_on_a_phone()
    {
        await using var services = new Services(fixture.App.Nats);
        await services.CreateStreamAsync("PHONED");
        await services.AddConsumerAsync("PHONED", $"consumer-{new string('a', 60)}");
        await fixture.AddFailureAsync("PHONED", "PHONED.a");
        await fixture.AddFailureAsync("PHONED", "PHONED.b");
        await fixture.AddFailureAsync("PHONED", "$KV.phoned.c");
        await fixture.AddUserAsync("olivia", "Operator");

        await RealBrowser.RunAsync(
            fixture.Address,
            async browser =>
            {
                await browser.OpenSignedOutAsync("/failures?stream=PHONED");
                await browser.SignInAsync("olivia");
                await browser.Page.GetByRole(AriaRole.Link, new() { Name = "Replay all" }).ClickAsync();
                await Expect(browser.Page.GetByText("1 of those to be sent will fail")).ToBeVisibleAsync();
                await AssertFitsAsync(browser);

                await browser.Button("Replay 3 now").ClickAsync();
                await Expect(browser.Page.GetByText("Finished")).ToBeVisibleAsync();
                await Expect(browser.Page.Locator("dt:text-is('Sent') + dd")).ToHaveTextAsync("2");
                await Expect(browser.Page.Locator("dt:text-is('Failed') + dd")).ToHaveTextAsync("1");
                (await browser.Page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"))
                    .ShouldBeTrue("the page scrolls sideways");
            },
            width: 375,
            height: 667);
    }

    [Fact]
    public async Task A_link_to_a_failure_still_opens_it_after_signing_in()
    {
        var id = await fixture.AddFailureAsync("LINKED", "LINKED.this");
        await fixture.AddFailureAsync("LINKED", "LINKED.newer");

        await RealBrowser.RunAsync(fixture.Address, async browser =>
        {
            await OpenAsync(browser, id, AppWithAdmin.Admin);

            await Expect(browser.Subject).ToHaveTextAsync("LINKED.this");
        });
    }

    [Theory]
    [InlineData(375, 667)]
    [InlineData(1024, 768)]
    public async Task The_page_fits_its_width_and_shows_the_status_of_an_open_failure(int width, int height)
    {
        await fixture.AddFailureAsync("NARROW", $"NARROW.{new string('a', 100)}");

        await RealBrowser.RunAsync(
            fixture.Address,
            async browser =>
            {
                await browser.OpenSignedOutAsync("/");
                await AssertFitsAsync(browser);
                await browser.SignInAsync(AppWithAdmin.Admin);
                await AssertFitsAsync(browser);

                await browser.Page.GotoAsync("/failures");
                var row = browser.Page.GetByRole(AriaRole.Link, new() { Name = "NARROW." }).First;
                await Expect(row).ToBeVisibleAsync();
                await AssertFitsAsync(browser);

                // From the list, because its rows then stay loaded beside the message.
                await row.ClickAsync();
                await Expect(browser.Status).ToBeInViewportAsync(new() { Ratio = 1 });
                await AssertFitsAsync(browser);
            },
            width,
            height);
    }

    private static async Task OpenAsync(RealBrowser browser, long id, string username)
    {
        await browser.OpenSignedOutAsync($"/failures/{id}");
        await browser.SignInAsync(username);
        await Expect(browser.Status).ToHaveTextAsync("Open");
    }

    /// <summary>The list and the open failure scroll by themselves, so the page can fit while one of them doesn't.</summary>
    private static async Task AssertFitsAsync(RealBrowser browser) =>
        (await browser.Page.EvaluateAsync<string[]>(
            """
            [document.documentElement, ...document.querySelectorAll('.scroller, .detail')]
              .filter((box) => box.scrollWidth > box.clientWidth)
              .map((box) => box.className || box.tagName)
            """))
        .ShouldBeEmpty("these scroll sideways");
}
