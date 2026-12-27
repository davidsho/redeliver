using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Playwright;

using Shouldly;

using Xunit;

using static Microsoft.Playwright.Assertions;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// Someone using the page in Chromium. Unlike <see cref="Browser"/>, it runs the page itself. The tests share one
/// Chromium, but each has cookies of its own.
/// </summary>
public sealed class RealBrowser
{
    /// <summary>Generous, because many other tests run at the same time. A test that passes doesn't wait for it.</summary>
    private const int MillisecondsToAppear = 20_000;

    private static readonly Lazy<Task<IBrowser>> Chromium = new(StartChromiumAsync);

    private readonly ConcurrentQueue<string> _errors = new();

    /// <summary>Why requests failed. Kept apart from the errors, because the page may have given up on them.</summary>
    private readonly ConcurrentQueue<string> _failedRequests = new();

    private readonly Uri _app;

    private RealBrowser(Uri app, IPage page)
    {
        _app = app;
        Page = page;
        page.PageError += (_, error) => _errors.Enqueue(error);
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                _errors.Enqueue($"{message.Text} ({message.Location})");
            }
        };
    }

    public IPage Page { get; }

    /// <summary>
    /// Fails if the test does, or if the browser's console shows an error. Then it saves a screenshot, which CI keeps.
    /// The scale is how many of a screenshot's pixels make up one of the page's, in each direction.
    /// </summary>
    public static async Task RunAsync(
        Uri app, Func<RealBrowser, Task> test, int width = 1280, int height = 720, float scale = 1)
    {
        await using var context = await (await Chromium.Value).NewContextAsync(
            new BrowserNewContextOptions
            {
                BaseURL = app.ToString(),
                ViewportSize = new ViewportSize { Width = width, Height = height },
                DeviceScaleFactor = scale
            });
        context.SetDefaultTimeout(MillisecondsToAppear);
        var browser = new RealBrowser(app, await context.NewPageAsync());
        await context.RouteAsync("**", browser.AnswerAsync);
        try
        {
            await test(browser);
            browser._errors.ShouldBeEmpty("the browser's console shows errors");
        }
        catch
        {
            await browser.SaveEvidenceAsync();
            throw;
        }
        finally
        {
            // The page may still be waiting for an answer.
            await context.UnrouteAllAsync(
                new BrowserContextUnrouteAllOptions { Behavior = UnrouteBehavior.IgnoreErrors });
        }
    }

    /// <summary>Opens an address while signed out.</summary>
    public Task OpenSignedOutAsync(string path) => ArriveSignedOutAsync(() => Page.GotoAsync(path));

    /// <summary>
    /// Does what loads the page while signed out. The page then asks who is signed in, and Chromium itself reports the
    /// answer, 401, as an error. This expects that one report, so that any other error still fails the test.
    /// </summary>
    public async Task ArriveSignedOutAsync(Func<Task> act)
    {
        await Page.RunAndWaitForConsoleMessageAsync(
            act,
            new PageRunAndWaitForConsoleMessageOptions { Predicate = message => message.Type == "error" });
        _errors.TryDequeue(out var report).ShouldBeTrue();
        report.ShouldNotBeNull().ShouldContain("401 (Unauthorized)");
        report.ShouldContain(new Uri(_app, "/api/session").ToString());
    }

    public async Task SignInAsync(string username)
    {
        await Page.GetByLabel("Username").FillAsync(username);
        await Page.GetByLabel("Password").FillAsync(AppWithAdmin.Password);
        await Button("Sign in").ClickAsync();
        await Expect(Button("Sign out")).ToBeVisibleAsync();
    }

    public ILocator Button(string name) =>
        Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = name, Exact = true });

    /// <summary>The open failure's status.</summary>
    public ILocator Status => Page.Locator("dt:text-is('Status') + dd");

    /// <summary>The open failure's subject.</summary>
    public ILocator Subject => Page.Locator("#message h3");

    /// <summary>
    /// Has Playwright send the page's request instead of Chromium. Chromium drops the requests it is about to send when
    /// the machine's network changes, which Docker does whenever another test starts or stops a container.
    /// </summary>
    /// <remarks>These requests have an Origin header, as Chromium's do, but no Sec-Fetch-Site.</remarks>
    private async Task AnswerAsync(IRoute route)
    {
        try
        {
            // The page itself decides how long to wait and which redirects to follow.
            var answer = await route.FetchAsync(new RouteFetchOptions { Timeout = 0, MaxRedirects = 0 });
            var isRedirect = route.Request.IsNavigationRequest && answer.Headers.ContainsKey("location");
            await route.FulfillAsync(isRedirect
                ? new RouteFulfillOptions { Response = answer, Status = 200, ContentType = "text/html", Body = PageThatOpens(answer) }
                : new RouteFulfillOptions { Response = answer });
        }
        catch (PlaywrightException problem)
        {
            // The page then can't load it. Chromium reports that as an error, but not why.
            _failedRequests.Enqueue($"{route.Request.Url}: {problem.Message}");
            await route.AbortAsync();
        }
    }

    /// <summary>
    /// Replaces a redirect. Chromium would follow it by itself, without letting Playwright send the next request.
    /// </summary>
    private static string PageThatOpens(IAPIResponse redirect)
    {
        var address = new Uri(new Uri(redirect.Url), redirect.Headers["location"]);
        return $"""<link rel="icon" href="data:,"><script>location.replace({JsonSerializer.Serialize(address)})</script>""";
    }

    private static async Task<IBrowser> StartChromiumAsync()
    {
        // Does nothing if it is there already.
        var result = await Task.Run(() => Microsoft.Playwright.Program.Main(["install", "--only-shell", "chromium"]));
        result.ShouldBe(0, "Chromium couldn't be installed");
        SetDefaultExpectTimeout(MillisecondsToAppear);
        return await (await Playwright.CreateAsync()).Chromium.LaunchAsync();
    }

    private async Task SaveEvidenceAsync()
    {
        // CI can't keep a file whose name has a colon, which the names of tests with parameters do.
        var name = Regex.Replace(TestContext.Current.Test!.TestDisplayName, @"[^\w.]+", "-");
        var path = Path.Combine(AppContext.BaseDirectory, "screenshots", $"{name}.png");
        var output = TestContext.Current.TestOutputHelper!;
        output.WriteLine($"The browser's console: {string.Join('\n', _errors)}");
        output.WriteLine($"Failed requests: {string.Join('\n', _failedRequests)}");
        try
        {
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = path });
            output.WriteLine($"Screenshot: {path}");
        }
        catch (Exception problem) when (problem is PlaywrightException or TimeoutException)
        {
            // Not thrown, because it would hide why the test failed.
            output.WriteLine($"There is no screenshot: {problem.Message}");
        }
    }
}
