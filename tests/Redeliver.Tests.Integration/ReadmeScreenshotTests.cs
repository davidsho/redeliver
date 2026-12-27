using System.Net;
using System.Text;

using Microsoft.Playwright;

using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

using static Microsoft.Playwright.Assertions;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Takes the README's screenshots, of a made-up shop. ./screenshots.sh saves them in docs/images. Any other run saves
/// them next to the tests, which shows that they can still be taken.
/// </summary>
public sealed class ReadmeScreenshotTests(ListeningAppWithAdmin fixture) : IClassFixture<ListeningAppWithAdmin>
{
    private const string Operator = "olivia";

    private const string Order =
        """{"orderId":"A-10428","customer":"Ada Example","email":"ada@example.com","total":19.00,"currency":"EUR"}""";

    private static readonly string Folder =
        Environment.GetEnvironmentVariable("SCREENSHOTS_FOLDER") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "readme-screenshots");

    [Fact]
    public async Task A_failure_is_read_and_its_replay_shows_the_receivers()
    {
        await FailMessagesAsync();
        await fixture.AddUserAsync(Operator, "Operator");

        // GitHub shows the README at most about 850 pixels wide, so a wider page would be too small to read.
        await RealBrowser.RunAsync(
            fixture.Address,
            async browser =>
            {
                var page = browser.Page;
                await browser.OpenSignedOutAsync("/failures");
                await browser.SignInAsync(Operator);
                await page.GetByRole(AriaRole.Link, new() { Name = "The payment provider" }).ClickAsync();
                await Expect(page.GetByText("ada@example.com")).ToBeVisibleAsync();
                await SaveAsync(page, "failure.png");

                await browser.Button("Replay").ClickAsync();
                await Expect(page.GetByRole(AriaRole.Cell, new() { Name = "sales-report" })).ToBeVisibleAsync();
                // In case other fonts make the page longer.
                await browser.Button("Replay now").ScrollIntoViewIfNeededAsync();
                await SaveAsync(page, "replay.png");
            },
            width: 1000,
            // Ends just below what a replay asks, and not in the middle of the button after it.
            height: 794,
            scale: 2);
    }

    private static async Task SaveAsync(IPage page, string name) =>
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(Folder, name) });

    /// <summary>Two services fail, and another stream copies the orders, so that a replay reaches more than one.</summary>
    private async Task FailMessagesAsync()
    {
        await using var services = new Services(fixture.App.Nats);
        await services.CreateStreamAsync(new StreamConfig("ORDERS", ["orders.>"]));
        await services.AddConsumerAsync("ORDERS", "billing", filters: "orders.created");
        await services.AddConsumerAsync("ORDERS", "confirmation-emails", filters: "orders.created");
        await services.AddConsumerAsync("ORDERS", "shipping", deliveries: 3, filters: "orders.paid");
        await services.CreateStreamAsync(
            new StreamConfig { Name = "ANALYTICS", Sources = [new StreamSource { Name = "ORDERS" }] });
        await services.AddConsumerAsync("ANALYTICS", "sales-report");

        await FailAsync("orders.created", "billing", "Currency 'EURO' isn't supported");
        await services.PublishAsync("orders.paid", Encoding.UTF8.GetBytes("""{"orderId":"A-10391"}"""));
        await services.RejectNextAsync("ORDERS", "shipping", deliveries: 3);
        await FailAsync("orders.created", "billing", "The payment provider didn't answer in 30 seconds");
        await FailAsync("orders.paid", "shipping", "The order has no address");
        await FailAsync("orders.created", "billing", "The order has no items");

        using var browser = new Browser(fixture.App);
        (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        (await new FailureList(browser).WaitForAsync(answer => answer.Failures.Count == 5, FailureList.TimeToRecover))
            .Failures.Count.ShouldBe(5);
        // As if they had failed one after another, because they would all show the same time otherwise.
        await fixture.Postgres.QueryAsync(
            """
            UPDATE "Failures" SET "AnnouncedAt" = "AnnouncedAt"
                - ((SELECT max("Sequence") FROM "Failures") + 1 - "Sequence") * interval '17 minutes 23 seconds'
            """);

        async Task FailAsync(string subject, string consumer, string reason)
        {
            await services.PublishAsync(subject, Encoding.UTF8.GetBytes(Order));
            await services.TerminateNextAsync("ORDERS", consumer, reason);
        }
    }
}
