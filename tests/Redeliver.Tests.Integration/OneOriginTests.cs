using System.Net;
using System.Text.RegularExpressions;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class OneOriginTests
{
    [Fact]
    public async Task The_app_serves_the_UI_and_the_API_from_one_address()
    {
        await using var app = await RedeliverApp.StartNewAsync();
        using var client = app.CreateClient();

        using var page = await client.GetAsync("/", TestContext.Current.CancellationToken);
        using var api = await client.GetAsync("/api/connection", TestContext.Current.CancellationToken);

        page.StatusCode.ShouldBe(HttpStatusCode.OK, "build the UI first, with ./verify.sh or 'npm run build' in ui/");
        (await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("<app-root");
        api.StatusCode.ShouldBe(HttpStatusCode.OK);
        api.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/json");
    }

    /// <summary>The page says that an address doesn't exist, so it is the answer to those too.</summary>
    [Theory]
    [InlineData("/failures", HttpStatusCode.OK)]
    [InlineData("/failures/7?stream=ORDERS&show=message", HttpStatusCode.OK)]
    [InlineData("/messages?stream=ORDERS", HttpStatusCode.OK)]
    [InlineData("/messages/42?stream=ORDERS", HttpStatusCode.OK)]
    [InlineData("/new-message", HttpStatusCode.OK)]
    [InlineData("/users", HttpStatusCode.OK)]
    [InlineData("/audit?username=olivia", HttpStatusCode.OK)]
    [InlineData("/password", HttpStatusCode.OK)]
    [InlineData("/messages/first", HttpStatusCode.NotFound)]
    [InlineData("/nothing/here", HttpStatusCode.NotFound)]
    [InlineData("/failures/7.", HttpStatusCode.NotFound)]
    [InlineData("/failures/seven", HttpStatusCode.NotFound)]
    public async Task Every_address_outside_the_API_opens_the_page_for_anyone(string address, HttpStatusCode status)
    {
        await using var app = await RedeliverApp.StartNewAsync();
        using var client = app.CreateClient();

        using var page = await client.GetAsync(address, TestContext.Current.CancellationToken);

        page.StatusCode.ShouldBe(status);
        page.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("text/html");
        (await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("<app-root");
    }

    [Fact]
    public async Task The_files_that_the_page_needs_are_served_and_a_missing_one_is_not_found()
    {
        await using var app = await RedeliverApp.StartNewAsync();
        using var client = app.CreateClient();
        var page = await client.GetStringAsync("/failures/7", TestContext.Current.CancellationToken);
        var script = Regex.Match(page, "src=\"([^\"]+\\.js)\"").Groups[1].Value;

        using var found = await client.GetAsync($"/{script}", TestContext.Current.CancellationToken);
        using var missing = await client.GetAsync("/main-OLD.js", TestContext.Current.CancellationToken);

        found.StatusCode.ShouldBe(HttpStatusCode.OK);
        found.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("text/javascript");
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_API_address_that_does_not_exist_is_not_answered_with_the_page()
    {
        await using var app = await RedeliverApp.StartNewAsync();
        using var client = app.CreateClient();

        using var answer = await client.GetAsync("/api/nothing", TestContext.Current.CancellationToken);

        answer.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }
}
