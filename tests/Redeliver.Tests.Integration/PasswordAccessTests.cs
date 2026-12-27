using System.Diagnostics;
using System.Net;

using Microsoft.Extensions.DependencyInjection;

using Redeliver.Accounts;
using Redeliver.SingleSignOn;
using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Who can use a password while single sign-on is on, and what happens when it is turned on or off. The provider can't
/// be reached in any of these tests, so they also prove that Admins don't need it. Each test has an app of its own.
/// </summary>
public sealed class PasswordAccessTests : IAsyncLifetime
{
    private const string Issuer = "https://login.example.com";

    private readonly AppWithAdmin _fixture = new();
    private RedeliverApp? _restarted;

    private RedeliverApp App => _restarted ?? _fixture.App;

    public ValueTask InitializeAsync() => _fixture.InitializeAsync();

    public async ValueTask DisposeAsync()
    {
        if (_restarted is not null)
        {
            await _restarted.StopAsync();
        }

        await _fixture.DisposeAsync();
    }

    [Fact]
    public async Task Turning_single_sign_on_on_ends_the_sessions_of_everyone_but_Admins_and_turning_it_off_lets_them_sign_in()
    {
        string[] others = ["viewer", "operator", "publisher"];
        var sessions = new Dictionary<string, string>();
        foreach (var username in others)
        {
            await _fixture.AddUserAsync(username, $"{char.ToUpperInvariant(username[0])}{username[1..]}");
            sessions[username] = await SignInAsync(username);
        }

        var admin = await SignInAsync(AppWithAdmin.Admin);

        await RestartAsync(isSingleSignOnOn: true);

        (await ReadStatusAsync(admin)).ShouldBe(HttpStatusCode.OK);
        foreach (var username in others)
        {
            (await ReadStatusAsync(sessions[username])).ShouldBe(HttpStatusCode.Unauthorized, username);
            using var browser = new Browser(App);
            var refused = await browser.SignInAsync(username, AppWithAdmin.Password);
            refused.Status.ShouldBe(HttpStatusCode.Forbidden);
            refused.Detail.ShouldNotBeNull().ShouldContain("Use single sign-on");
            refused.SetCookie.ShouldBeNull();
            var wrong = await browser.SignInAsync(username, "wrong horse battery");
            var unknown = await browser.SignInAsync("nobody", "wrong horse battery");
            wrong.Status.ShouldBe(HttpStatusCode.Unauthorized);
            wrong.Detail.ShouldBe(unknown.Detail);
        }

        await SignInAsync(AppWithAdmin.Admin);
        await AssertOnlySessionsOfAsync(AppWithAdmin.Admin);

        await RestartAsync(isSingleSignOnOn: false);

        foreach (var username in others)
        {
            (await ReadStatusAsync(sessions[username])).ShouldBe(HttpStatusCode.Unauthorized, "an old session must not return");
            await SignInAsync(username);
        }

        (await _fixture.Postgres.QueryAsync(
            """
            SELECT concat_ws('|', "Result", "Detail") FROM "AuditEntries" WHERE "Username" = 'viewer' ORDER BY "Id"
            """)).ShouldBe("Succeeded\nRefused|Must use single sign-on\nFailed\nSucceeded");
    }

    [Fact]
    public async Task Turning_single_sign_on_off_ends_the_sessions_that_came_through_it()
    {
        await _fixture.AddUserAsync("disabled", "Viewer");
        await _fixture.Postgres.QueryAsync("""UPDATE "Users" SET "IsDisabled" = true WHERE "Username" = 'disabled'""");
        await RestartAsync(isSingleSignOnOn: true);
        // An Admin, because the others would lose their session for their role alone if their kind of user were mixed up.
        var admin = await SignInThroughProviderAsync("olivia", AppWithSingleSignOn.Admins);
        var viewer = await SignInThroughProviderAsync("victor", AppWithSingleSignOn.Viewers);
        (await ReadStatusAsync(admin)).ShouldBe(HttpStatusCode.OK);
        (await ReadStatusAsync(viewer)).ShouldBe(HttpStatusCode.OK);

        await RestartAsync(isSingleSignOnOn: false);

        (await ReadStatusAsync(admin)).ShouldBe(HttpStatusCode.Unauthorized);
        (await ReadStatusAsync(viewer)).ShouldBe(HttpStatusCode.Unauthorized);
        using var browser = new Browser(App);
        (await browser.SignInAsync("olivia", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.SignInAsync("disabled", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Forbidden);
        await AssertOnlySessionsOfAsync();

        await RestartAsync(isSingleSignOnOn: true);
        (await ReadStatusAsync(admin)).ShouldBe(HttpStatusCode.Unauthorized, "an old session must not return");
    }

    [Fact]
    public async Task While_single_sign_on_is_on_an_Admin_can_add_only_Admins()
    {
        await RestartAsync(isSingleSignOnOn: true);
        using var admin = await SignInAsAdminAsync();
        var users = new UserList(admin);

        foreach (var role in new[] { "viewer", "operator", "publisher" })
        {
            var refused = await users.AddAsync("added", role);
            refused.Status.ShouldBe(HttpStatusCode.Conflict);
            refused.Detail.ShouldNotBeNull().ShouldContain("only Admins");
        }

        (await users.ReadAsync()).ShouldHaveSingleItem();
        (await users.AddAsync("added", "admin")).Status.ShouldBe(HttpStatusCode.NoContent);
        using var browser = new Browser(App);
        (await browser.SignInAsync("added", UserList.TemporaryPassword)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task While_single_sign_on_is_on_an_Admin_who_is_given_another_role_loses_access_at_once()
    {
        await _fixture.AddUserAsync("other", "Admin");
        await RestartAsync(isSingleSignOnOn: true);
        using var admin = await SignInAsAdminAsync();
        var users = new UserList(admin);
        var session = await SignInAsync("other");
        var id = (await users.FindAsync("other")).Id;

        (await users.ChangeRoleAsync(id, "publisher")).Status.ShouldBe(HttpStatusCode.NoContent);

        (await ReadStatusAsync(session)).ShouldBe(HttpStatusCode.Unauthorized);
        using var browser = new Browser(App);
        (await browser.SignInAsync("other", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Forbidden);

        (await users.ChangeRoleAsync(id, "admin")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await ReadStatusAsync(session)).ShouldBe(HttpStatusCode.Unauthorized, "an old session must not return");
        await SignInAsync("other");
    }

    /// <summary>
    /// The role is changed directly, because Redeliver also deletes the sessions when an Admin changes it or the app
    /// starts, which would hide that each request is checked.
    /// </summary>
    [Fact]
    public async Task While_single_sign_on_is_on_each_request_checks_that_a_password_user_is_an_Admin()
    {
        await _fixture.AddUserAsync("other", "Admin");
        await RestartAsync(isSingleSignOnOn: true);
        var session = await SignInAsync("other");
        (await ReadStatusAsync(session)).ShouldBe(HttpStatusCode.OK);

        await _fixture.Postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Publisher' WHERE "Username" = 'other'""");

        (await ReadStatusAsync(session)).ShouldBe(HttpStatusCode.Unauthorized);
        (await _fixture.Postgres.QueryAsync("""SELECT count(*) FROM "Sessions" """)).ShouldBe("1", "nothing deleted it");
    }

    [Fact]
    public async Task While_single_sign_on_is_on_the_bulk_replay_of_an_Admin_who_is_given_another_role_stops()
    {
        await _fixture.AddUserAsync("other", "Admin");
        await RestartAsync(isSingleSignOnOn: true);
        await using var services = new Services(App.Nats);
        await services.CreateStreamAsync("LONG");
        for (var number = 0; number < 5; number++)
        {
            await _fixture.AddFailureAsync("LONG", "LONG.a");
        }

        using var admin = await SignInAsAdminAsync();
        using var other = new Browser(App);
        await other.SignInAsync("other", AppWithAdmin.Password);
        var id = await new BulkReplayJobs(other).StartAsync("?stream=LONG", rate: 1);
        var jobs = new BulkReplayJobs(admin);
        await jobs.WaitUntilSentAsync(id, 1);

        var users = new UserList(admin);
        (await users.ChangeRoleAsync((await users.FindAsync("other")).Id, "operator")).Status
            .ShouldBe(HttpStatusCode.NoContent);

        var job = await jobs.WaitUntilEndedAsync(id);
        job.State.ShouldBe("interrupted");
        job.Problem.ShouldBe("other, who started it, must use single sign-on.");
        job.Remaining.ShouldBeGreaterThanOrEqualTo(3);
    }

    /// <summary>
    /// When single sign-on is new, a whole office may try its passwords first. That must not stop its Admin, or single
    /// sign-on itself, which shares the limit.
    /// </summary>
    [Fact]
    public async Task Being_told_to_use_single_sign_on_does_not_count_as_a_failed_attempt()
    {
        await _fixture.AddUserAsync("viewer", "Viewer");
        await RestartAsync(isSingleSignOnOn: true);
        using var office = new Browser(App);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            (await office.SignInAsync("viewer", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await office.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>Starts the app again with the same NATS server and database, as after changing its settings.</summary>
    private async Task RestartAsync(bool isSingleSignOnOn)
    {
        await App.StopAsync();
        _restarted = new RedeliverApp(
            _fixture.App.Nats,
            postgres: _fixture.Postgres.ConnectionString,
            singleSignOn: isSingleSignOnOn ? AppWithSingleSignOn.VariablesFor("http://127.0.0.1:1", "redeliver") : null);
        (await _restarted.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
    }

    private async Task<Browser> SignInAsAdminAsync()
    {
        var browser = new Browser(App);
        (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        return browser;
    }

    /// <summary>Returns the session's cookie, because a browser can't outlive the app it was made for.</summary>
    private async Task<string> SignInAsync(string username)
    {
        using var browser = new Browser(App);
        var answer = await browser.SignInAsync(username, AppWithAdmin.Password);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return answer.SetCookie!.Split(';')[0];
    }

    /// <summary>Does what Redeliver does once the provider has said who someone is.</summary>
    private async Task<string> SignInThroughProviderAsync(string name, string group)
    {
        await using var request = App.Services.CreateAsyncScope();
        var token = await request.ServiceProvider.GetRequiredService<ProviderSignIn>().SignInAsync(
            new ProviderAccount(Issuer, name, name, [group], AreRoleValuesLeftOut: false),
            new CallerAttempt(),
            TestContext.Current.CancellationToken);
        return $"{SessionAuthentication.CookieName}={token}";
    }

    private async Task<HttpStatusCode> ReadStatusAsync(string cookie)
    {
        using var browser = new Browser(App);
        return (await browser.SendAsync(HttpMethod.Get, "/api/session", body: null, ("Cookie", cookie))).Status;
    }

    /// <summary>What has ended is deleted soon after the app starts.</summary>
    private async Task AssertOnlySessionsOfAsync(string username = "")
    {
        var waited = Stopwatch.StartNew();
        var stored = await ReadAsync();
        while (stored != username && waited.Elapsed < FailureList.TimeToRecover)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            stored = await ReadAsync();
        }

        stored.ShouldBe(username);

        Task<string> ReadAsync() => _fixture.Postgres.QueryAsync(
            """SELECT DISTINCT "Username" FROM "Sessions" JOIN "Users" ON "Id" = "UserId" ORDER BY 1""");
    }
}
