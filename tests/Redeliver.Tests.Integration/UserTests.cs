using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Managing users. The tests share one app, so each uses usernames of its own.</summary>
public sealed class UserTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private readonly Browser _admin = new(fixture.App);

    private UserList Users => new(_admin);

    public async ValueTask InitializeAsync() =>
        (await _admin.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

    public ValueTask DisposeAsync()
    {
        _admin.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("viewer")]
    [InlineData("operator")]
    [InlineData("publisher")]
    [InlineData("admin")]
    public async Task An_added_user_has_the_chosen_role_and_must_change_the_temporary_password(string role)
    {
        var answer = await Users.AddAsync($" added-{role} ", role);

        answer.Status.ShouldBe(HttpStatusCode.NoContent, answer.Body);
        using var browser = new Browser(fixture.App);
        var signedIn = await browser.SignInAsync($"added-{role}", UserList.TemporaryPassword);
        signedIn.Status.ShouldBe(HttpStatusCode.OK, signedIn.Body);
        signedIn.Read("role").ShouldBe(role);
        signedIn.Read("mustChangePassword").ShouldBe("True");
        (await browser.ReadSessionAsync()).Read("mustChangePassword").ShouldBe("True");
        (await ReadAuditAsync($"added-{role}")).ShouldBe(
            $"admin|AddUser|Succeeded|Role: {role}", StringCompareShould.IgnoreCase);
    }

    [Fact]
    public async Task The_list_holds_every_user_by_name_without_their_passwords()
    {
        await Users.AddAsync("list-b", "operator");
        await Users.AddAsync("List-a");
        await Users.DisableAsync((await Users.FindAsync("List-a")).Id);

        var listed = (await Users.ReadAsync()).Where(user => user.Username.StartsWith("list-", StringComparison.OrdinalIgnoreCase));
        var body = (await _admin.SendAsync(HttpMethod.Get, "/api/users")).Body;

        listed.Select(user => (user.Username, user.Role, user.IsDisabled, user.MustChangePassword)).ShouldBe(
            [("List-a", "viewer", true, true), ("list-b", "operator", false, true)]);
        body.ShouldNotContain("hash", Case.Insensitive);
    }

    [Theory]
    [InlineData("taken")]
    [InlineData("TAKEN")]
    [InlineData(" Taken ")]
    public async Task A_username_that_exists_in_any_case_is_refused(string username)
    {
        await Users.AddAsync("Taken");

        var answer = await Users.AddAsync(username);

        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("already");
    }

    [Fact]
    public async Task Of_requests_at_the_same_moment_for_one_username_one_succeeds()
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(number => Users.AddAsync(number % 2 == 0 ? "at-once" : "AT-ONCE")));

        answers.Select(answer => answer.Status).Order().ShouldBe(
            [HttpStatusCode.NoContent, .. Enumerable.Repeat(HttpStatusCode.Conflict, 7)]);
    }

    [Theory]
    [InlineData("""{"username":"wrong","role":"viewer","password":"elevenchars"}""")]
    [InlineData("""{"username":" ","role":"viewer","password":"correct horse battery"}""")]
    [InlineData("""{"username":"wrong","role":"owner","password":"correct horse battery"}""")]
    [InlineData("""{"username":"wrong","role":7,"password":"correct horse battery"}""")]
    [InlineData("""{"username":"wrong","password":"correct horse battery"}""")]
    public async Task A_user_Redeliver_cannot_accept_is_refused(string body)
    {
        var answer = await _admin.SendAsync(
            HttpMethod.Post, "/api/users", System.Text.Json.JsonDocument.Parse(body).RootElement);

        answer.Status.ShouldBe(HttpStatusCode.BadRequest);
        (await Users.ReadAsync()).ShouldNotContain(user => user.Username == "wrong");
    }

    [Fact]
    public async Task A_changed_role_applies_from_the_next_request_of_the_same_session()
    {
        using var browser = await AddAndSignInAsync("role", "Viewer");
        var id = (await Users.FindAsync("role")).Id;
        (await ReplayNothingAsync(browser)).ShouldBe(HttpStatusCode.Forbidden);

        (await Users.ChangeRoleAsync(id, "operator")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await ReplayNothingAsync(browser)).ShouldNotBe(HttpStatusCode.Forbidden);
        (await browser.ReadSessionAsync()).Read("role").ShouldBe("operator");

        (await Users.ChangeRoleAsync(id, "viewer")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await ReplayNothingAsync(browser)).ShouldBe(HttpStatusCode.Forbidden);
        (await ReadAuditAsync("role")).ShouldBe(
            "admin|ChangeRole|Succeeded|Viewer to Operator\nadmin|ChangeRole|Succeeded|Operator to Viewer");

        static async Task<HttpStatusCode> ReplayNothingAsync(Browser browser) =>
            (await browser.SendAsync(HttpMethod.Post, "/api/failures/0/replay", new { version = 0 })).Status;
    }

    [Fact]
    public async Task A_role_that_does_not_exist_is_refused()
    {
        await fixture.AddUserAsync("no-such-role", "Viewer");
        var id = (await Users.FindAsync("no-such-role")).Id;

        (await _admin.SendAsync(HttpMethod.Post, $"/api/users/{id}/role", new { role = 7 })).Status
            .ShouldBe(HttpStatusCode.BadRequest);

        (await Users.FindAsync("no-such-role")).Role.ShouldBe("viewer");
    }

    [Fact]
    public async Task Disabling_a_user_ends_every_session_at_once_and_stops_sign_in_until_they_are_enabled()
    {
        using var first = await AddAndSignInAsync("disabled", "Operator");
        using var second = new Browser(fixture.App);
        await second.SignInAsync("disabled", AppWithAdmin.Password);
        using var other = await AddAndSignInAsync("not-disabled", "Operator");
        var id = (await Users.FindAsync("disabled")).Id;

        (await Users.DisableAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await first.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await second.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await other.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK, "only one user was disabled");
        var refused = await first.SignInAsync("disabled", AppWithAdmin.Password);
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.Detail.ShouldNotBeNull().ShouldContain("disabled");
        refused.SetCookie.ShouldBeNull();
        (await first.SignInAsync("disabled", "wrong horse battery")).Detail
            .ShouldBe("The username or password is wrong.", "only someone with the password may learn that it is disabled");

        (await Users.EnableAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await first.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized, "an old session must not return");
        (await first.SignInAsync("disabled", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        (await ReadAuditAsync("disabled")).ShouldBe("admin|DisableUser|Succeeded\nadmin|EnableUser|Succeeded");
    }

    [Fact]
    public async Task Resetting_a_password_ends_every_session_at_once_and_the_new_one_must_be_changed()
    {
        using var browser = await AddAndSignInAsync("reset", "Operator");

        (await Users.ResetPasswordAsync((await Users.FindAsync("reset")).Id)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.SignInAsync("reset", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.SignInAsync("reset", UserList.TemporaryPassword)).Read("mustChangePassword").ShouldBe("True");
        (await ReadAuditAsync("reset")).ShouldBe("admin|ResetPassword|Succeeded");
    }

    [Fact]
    public async Task A_temporary_password_that_is_too_short_is_refused_and_changes_nothing()
    {
        using var browser = await AddAndSignInAsync("short", "Viewer");

        (await Users.ResetPasswordAsync((await Users.FindAsync("short")).Id, "elevenchars")).Status
            .ShouldBe(HttpStatusCode.BadRequest);

        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>Checking a password takes a moment, in which an Admin can disable the user.</summary>
    [Theory]
    [InlineData("caught-disabled", "\"IsDisabled\" = true", HttpStatusCode.Forbidden)]
    [InlineData("caught-reset", "\"PasswordHash\" = 'another'", HttpStatusCode.Unauthorized)]
    public async Task A_sign_in_that_was_under_way_when_the_user_changed_starts_no_session(
        string username, string change, HttpStatusCode expected)
    {
        await fixture.AddUserAsync(username, "Viewer");
        using var browser = new Browser(fixture.App);
        // What UserManagement does, but slowly.
        var changing = fixture.Postgres.QueryAsync(
            $"""
            BEGIN;
            SELECT pg_advisory_xact_lock(hashtextextended('users', 0));
            UPDATE "Users" SET {change} WHERE "Username" = '{username}';
            SELECT pg_sleep(3);
            COMMIT;
            """);
        while (!changing.IsCompleted && await fixture.Postgres.QueryAsync("SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep'") == "0")
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }

        var answer = await browser.SignInAsync(username, AppWithAdmin.Password);
        await changing;

        answer.Status.ShouldBe(expected);
        (await fixture.Postgres.QueryAsync(
            $"""SELECT count(*) FROM "Sessions" JOIN "Users" ON "Id" = "UserId" WHERE "Username" = '{username}'"""))
            .ShouldBe("0");
    }

    [Fact]
    public async Task A_change_that_changes_nothing_is_not_recorded()
    {
        await fixture.AddUserAsync("same", "Viewer");
        var id = (await Users.FindAsync("same")).Id;

        (await Users.ChangeRoleAsync(id, "viewer")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await Users.EnableAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await ReadAuditAsync("same")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_user_who_does_not_exist_is_not_found()
    {
        (await Users.ChangeRoleAsync(Guid.Empty, "viewer")).Status.ShouldBe(HttpStatusCode.NotFound);
        (await Users.ResetPasswordAsync(Guid.Empty)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await Users.DisableAsync(Guid.Empty)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await Users.EnableAsync(Guid.Empty)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_change_that_cannot_be_recorded_does_not_happen()
    {
        using var browser = await AddAndSignInAsync("unrecorded", "Viewer");
        var id = (await Users.FindAsync("unrecorded")).Id;
        await fixture.Postgres.QueryAsync(
            """
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE INSERT ON "AuditEntries" FOR EACH ROW
                WHEN (NEW."AffectedUsername" LIKE 'unrecorded%') EXECUTE FUNCTION fail();
            """);

        (await Users.AddAsync("unrecorded-new")).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await Users.ChangeRoleAsync(id, "admin")).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await Users.ResetPasswordAsync(id)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await Users.DisableAsync(id)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await Users.ReadAsync()).ShouldNotContain(user => user.Username == "unrecorded-new");
        (await browser.ReadSessionAsync()).Read("role").ShouldBe("viewer");
        (await browser.SignInAsync("unrecorded", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<Browser> AddAndSignInAsync(string username, string role)
    {
        await fixture.AddUserAsync(username, role);
        var browser = new Browser(fixture.App);
        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        return browser;
    }

    private Task<string> ReadAuditAsync(string affected) =>
        fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "Username", "Action", "Result", "Detail")
            FROM "AuditEntries" WHERE "AffectedUsername" = '{affected}' ORDER BY "Id"
            """);
}
