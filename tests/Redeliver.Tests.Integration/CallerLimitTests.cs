using System.Net;

using Microsoft.Extensions.Logging.Testing;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// The limit on failed attempts from one address. The tests share one app, so each has addresses and usernames of its
/// own.
/// </summary>
public sealed class CallerLimitTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>
{
    private const int FailuresAllowed = 20;
    private const string WrongPassword = "wrong horse battery";

    [Fact]
    public async Task Failed_setups_count_too_and_setup_is_refused_as_well()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        var code = await app.ReadSetupCodeAsync();
        using var browser = new Browser(app);
        using var elsewhere = new Browser(app);
        for (var attempt = 0; attempt < FailuresAllowed / 2; attempt++)
        {
            (await browser.SetUpAsync("WRONG-CODE", "david", AppWithAdmin.Password)).Status
                .ShouldBe(HttpStatusCode.Forbidden);
            (await browser.SignInAsync($"nobody{attempt}", WrongPassword)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await browser.SetUpAsync(code, "david", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.TooManyRequests);
        (await elsewhere.SetUpAsync(code, "david", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.NoContent);

        // An Admin exists now, which is another way to be refused and recorded.
        for (var attempt = 0; attempt < FailuresAllowed; attempt++)
        {
            (await elsewhere.SetUpAsync(code, "david", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Conflict);
        }

        (await elsewhere.SetUpAsync(code, "david", AppWithAdmin.Password)).Status
            .ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task The_refusal_says_when_to_try_again_and_is_the_same_whether_or_not_the_username_exists()
    {
        using var browser = new Browser(fixture.App);
        await FailAsync(browser, FailuresAllowed);

        var existing = await browser.SignInAsync(AppWithAdmin.Admin, WrongPassword);
        var unknown = await browser.SignInAsync("no-such-user", WrongPassword);
        fixture.App.Clock.Advance(TimeSpan.FromMinutes(10));
        var later = await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);

        existing.Status.ShouldBe(HttpStatusCode.TooManyRequests);
        existing.Detail.ShouldNotBeNull().ShouldContain("Try again in 15 minutes.");
        unknown.Status.ShouldBe(existing.Status);
        unknown.Detail.ShouldBe(existing.Detail);
        later.Detail.ShouldNotBeNull().ShouldContain("Try again in 5 minutes.");
    }

    [Fact]
    public async Task Refused_attempts_add_no_audit_entries_and_the_log_names_the_address_once()
    {
        using var browser = new Browser(fixture.App);
        await FailAsync(browser, FailuresAllowed - 1);
        LogEntries(browser).ShouldBeEmpty();
        await FailAsync(browser, 1);
        var recorded = await CountAuditEntriesAsync(browser);

        await FailAsync(browser, 30);

        recorded.ShouldBe(FailuresAllowed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        (await CountAuditEntriesAsync(browser)).ShouldBe(recorded);
        LogEntries(browser).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_address_that_keeps_failing_as_its_old_failures_expire_is_not_logged_each_time()
    {
        using var browser = new Browser(fixture.App);
        await FailAsync(browser, 1);
        fixture.App.Clock.Advance(TimeSpan.FromMinutes(5));
        await FailAsync(browser, FailuresAllowed - 1);
        LogEntries(browser).ShouldHaveSingleItem();

        fixture.App.Clock.Advance(TimeSpan.FromMinutes(10));
        // Only the first failure has expired, so there is room for one more.
        (await browser.SignInAsync("one-more", WrongPassword)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.SignInAsync("one-more", WrongPassword)).Status.ShouldBe(HttpStatusCode.TooManyRequests);

        LogEntries(browser).ShouldHaveSingleItem();
    }

    /// <summary>Such an attempt is recorded, so otherwise one username would be enough to fill the audit log.</summary>
    [Fact]
    public async Task Attempts_refused_because_of_the_username_count_too()
    {
        using var browser = new Browser(fixture.App);

        for (var attempt = 0; attempt < FailuresAllowed + 10; attempt++)
        {
            await browser.SignInAsync("always-the-same", WrongPassword);
        }

        (await fixture.Postgres.QueryAsync(
            """SELECT count(*) FROM "AuditEntries" WHERE "Username" = 'always-the-same' """)).ShouldBe("20");
    }

    [Fact]
    public async Task Successful_sign_ins_do_not_count()
    {
        using var browser = new Browser(fixture.App);

        for (var attempt = 0; attempt <= FailuresAllowed; attempt++)
        {
            (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Theory]
    [InlineData("2001:db8:1:1::1", "2001:db8:1:1:ffff::2", HttpStatusCode.TooManyRequests)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", HttpStatusCode.OK)]
    [InlineData("::ffff:198.51.100.1", "198.51.100.1", HttpStatusCode.TooManyRequests)]
    [InlineData("::ffff:198.51.100.2", "::ffff:198.51.100.3", HttpStatusCode.OK)]
    public async Task An_IPv6_network_counts_as_one_address_but_IPv4_addresses_never_do(
        string failing, string other, HttpStatusCode expected)
    {
        using var browser = new Browser(fixture.App, failing);
        using var otherBrowser = new Browser(fixture.App, other);

        await FailAsync(browser, FailuresAllowed);

        (await otherBrowser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(expected);
    }

    [Fact]
    public async Task Someone_already_signed_in_at_that_address_is_not_affected()
    {
        await fixture.AddUserAsync("colleague", "Viewer");
        using var colleague = new Browser(fixture.App);
        using var browser = new Browser(fixture.App, colleague.Address);
        (await colleague.SignInAsync("colleague", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

        await FailAsync(browser, FailuresAllowed);

        (await browser.SignInAsync("colleague", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.TooManyRequests);
        (await colleague.SendAsync(HttpMethod.Get, "/api/failures")).Status.ShouldBe(HttpStatusCode.OK);
        (await colleague.ChangePasswordAsync(AppWithAdmin.Password, "another horse battery")).Status
            .ShouldBe(HttpStatusCode.NoContent);
        (await colleague.SignOutAsync()).Status.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>With an account of their own they never fail, so only taking turns keeps them from holding others up.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task While_one_address_sends_sign_ins_non_stop_someone_else_can_sign_in(bool hasAccount)
    {
        const int atOnce = 1000;
        var flooderName = $"flooder-{hasAccount}";
        await fixture.AddUserAsync(flooderName, "Viewer");
        var timeThePageWaits = TimeSpan.FromSeconds(10);
        using var flooding = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var flooder = new Browser(fixture.App);
        using var browser = new Browser(fixture.App);
        var flood = Enumerable.Range(0, atOnce).Select(FloodAsync).ToArray();
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        using var patience = new CancellationTokenSource(timeThePageWaits);
        var answer = await browser.SignInUntilAsync(AppWithAdmin.Admin, AppWithAdmin.Password, patience.Token);
        await flooding.CancelAsync();
        await Task.WhenAll(flood);

        answer.Status.ShouldBe(HttpStatusCode.OK);

        async Task FloodAsync(int number)
        {
            try
            {
                for (var attempt = 0; !flooding.IsCancellationRequested; attempt++)
                {
                    await (hasAccount
                        ? flooder.SignInUntilAsync(flooderName, AppWithAdmin.Password, flooding.Token)
                        : flooder.SignInUntilAsync($"flood-{number}-{attempt}", WrongPassword, flooding.Token));
                }
            }
            catch (OperationCanceledException)
            {
                // The flood is over.
            }
        }
    }

    [Fact]
    public async Task Sign_ins_abandoned_while_they_wait_do_not_count_against_the_username()
    {
        await fixture.AddUserAsync("impatient", "Viewer");
        // Enough to keep every processor that checks passwords busy for longer than the user waits.
        var crowd = Enumerable.Range(0, 30 * Environment.ProcessorCount).Select(async number =>
        {
            using var stranger = new Browser(fixture.App);
            await stranger.SignInAsync($"crowd-{number}", WrongPassword);
        }).ToArray();
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        var abandoned = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            using var browser = new Browser(fixture.App);
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            return await Record.ExceptionAsync(
                () => browser.SignInUntilAsync("impatient", AppWithAdmin.Password, patience.Token));
        }));
        await Task.WhenAll(crowd);

        abandoned.ShouldAllBe(problem => problem is OperationCanceledException, "all should have had to wait");
        using var patient = new Browser(fixture.App);
        (await patient.SignInAsync("impatient", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.TooManyRequests)]
    public async Task Only_a_proxy_that_Redeliver_was_told_about_can_say_who_the_caller_is(
        bool isBehindProxy, HttpStatusCode expectedForAnotherCaller)
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString, isBehindProxy);
        using var proxy = new Browser(app);
        (await proxy.SetUpAsync(await app.ReadSetupCodeAsync(), "david", AppWithAdmin.Password)).Status
            .ShouldBe(HttpStatusCode.NoContent);

        // The proxy adds the caller's address after whatever the caller sent.
        for (var attempt = 0; attempt < FailuresAllowed; attempt++)
        {
            (await SignInAsync($"nobody{attempt}", WrongPassword, $"192.0.2.{attempt}, 203.0.113.7")).Status
                .ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await SignInAsync("david", AppWithAdmin.Password, "192.0.2.99, 203.0.113.7")).Status
            .ShouldBe(HttpStatusCode.TooManyRequests);
        (await SignInAsync("david", AppWithAdmin.Password, "203.0.113.8")).Status.ShouldBe(expectedForAnotherCaller);

        Task<Answer> SignInAsync(string username, string password, string forwardedFor) =>
            proxy.SendAsync(
                HttpMethod.Post, "/api/session", new { username, password }, ("X-Forwarded-For", forwardedFor));
    }

    /// <summary>Each with a different username, so that only the limit for the address can refuse them.</summary>
    private static async Task FailAsync(Browser browser, int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await browser.SignInAsync($"{browser.Address}-{Guid.NewGuid()}", WrongPassword);
        }
    }

    private IEnumerable<FakeLogRecord> LogEntries(Browser browser) =>
        fixture.App.Log.Where(entry => entry.GetStructuredStateValue("Address") == browser.Address);

    private Task<string> CountAuditEntriesAsync(Browser browser) =>
        fixture.Postgres.QueryAsync(
            $"""SELECT count(*) FROM "AuditEntries" WHERE "Username" LIKE '{browser.Address}-%' """);
}
