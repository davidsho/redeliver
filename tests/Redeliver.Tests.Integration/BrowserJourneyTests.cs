using Microsoft.Playwright;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

using static Microsoft.Playwright.Assertions;

namespace Redeliver.Tests.Integration;

/// <summary>What Redeliver is for, from an empty database to a message that is sent again, in a real browser.</summary>
public sealed class BrowserJourneyTests : FailureCaptureTest
{
    [Fact]
    public async Task The_first_Admin_finds_a_failed_message_and_replays_it()
    {
        await using var app = new RedeliverApp(Nats, postgres: Postgres.ConnectionString);
        var address = app.Listen();
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        await WaitUntilRecordingAsync();
        await CreateOrdersAsync();
        await TerminateAsync(1);
        await AssertStoredCountBecomesAsync("1");

        await RealBrowser.RunAsync(address, async browser =>
        {
            var page = browser.Page;
            await browser.OpenSignedOutAsync("/");
            await page.GetByLabel("Setup code").FillAsync(await app.ReadSetupCodeAsync());
            await page.GetByLabel("Username").FillAsync(AppWithAdmin.Admin);
            await page.GetByLabel("Password").FillAsync(AppWithAdmin.Password);
            await browser.Button("Create Admin").ClickAsync();

            await page.Locator("#failures").GetByRole(AriaRole.Button, new() { Name = "Failures" }).First.ClickAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = "ORDERS.created" }).ClickAsync();
            await Expect(browser.Status).ToHaveTextAsync("Open");
            await browser.Button("Replay").ClickAsync();
            await browser.Button("Replay now").ClickAsync();

            await Expect(page.GetByText("Stored in ORDERS at sequence 2")).ToBeVisibleAsync();
            await Expect(browser.Status).ToHaveTextAsync("Replayed");
        });

        var stored = await Services.ReadAllAsync("ORDERS");
        stored.Select(message => message.Subject).ShouldBe(["ORDERS.created", "ORDERS.created"]);
        stored[1].Data.ToArray().ShouldBe(stored[0].Data.ToArray());
    }
}
