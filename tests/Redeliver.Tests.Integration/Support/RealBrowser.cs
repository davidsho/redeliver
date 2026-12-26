using System.Collections.Concurrent;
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
    /// </summary>
    public static async Task RunAsync(Uri app, Func<RealBrowser, Task> test, int width = 1280, int height = 720)
    {
        await using var context = await (await Chromium.Value).NewContextAsync(
            new BrowserNewContextOptions
            {
                BaseURL = app.ToString(),
                ViewportSize = new ViewportSize { Width = width, Height = height }
            });
        context.SetDefaultTimeout(MillisecondsToAppear);
        var browser = new RealBrowser(app, await context.NewPageAsync());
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
    }

    /// <summary>
    /// Opens an address while signed out. The page then asks who is signed in, and Chromium itself reports the answer,
    /// 401, as an error. This expects that one report, so that any other error still fails the test.
    /// </summary>
    public async Task OpenSignedOutAsync(string path)
    {
        await Page.RunAndWaitForConsoleMessageAsync(
            () => Page.GotoAsync(path),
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
