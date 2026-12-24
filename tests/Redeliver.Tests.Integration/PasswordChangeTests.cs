using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Users changing their own password. The tests share one app, so each has a user of its own.</summary>
public sealed class PasswordChangeTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>
{
    private const string NewPassword = "another horse battery";

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Operator")]
    [InlineData("Publisher")]
    [InlineData("Admin")]
    public async Task Any_user_can_change_their_password_and_stays_signed_in_only_where_they_did(string role)
    {
        var username = $"changes-{role}";
        using var browser = await AddAndSignInAsync(username, role);
        using var elsewhere = await SignInAsync(username, AppWithAdmin.Password);

        var answer = await browser.ChangePasswordAsync(AppWithAdmin.Password, NewPassword);

        answer.Status.ShouldBe(HttpStatusCode.NoContent, answer.Body);
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK);
        (await elsewhere.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await elsewhere.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await elsewhere.SignInAsync(username, NewPassword)).Status.ShouldBe(HttpStatusCode.OK);
        (await ReadAuditAsync(username)).ShouldBe($"{username}|Succeeded");
    }

    [Fact]
    public async Task Changing_a_temporary_password_lets_the_user_do_everything_else()
    {
        using var browser = await AddAndSignInAsync("first-time", "Viewer", mustChange: true);
        (await browser.SendAsync(HttpMethod.Get, "/api/streams")).Status.ShouldBe(HttpStatusCode.Forbidden);

        (await browser.ChangePasswordAsync(AppWithAdmin.Password, NewPassword)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await browser.ReadSessionAsync()).Read("mustChangePassword").ShouldBe("False");
        (await browser.SendAsync(HttpMethod.Get, "/api/streams")).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("wrong-current", "wrong horse battery", NewPassword, HttpStatusCode.Forbidden)]
    [InlineData("short-new", AppWithAdmin.Password, "elevenchars", HttpStatusCode.BadRequest)]
    [InlineData("same-new", AppWithAdmin.Password, AppWithAdmin.Password, HttpStatusCode.BadRequest)]
    public async Task A_change_that_is_refused_changes_nothing_and_says_why(
        string username, string current, string wanted, HttpStatusCode expected)
    {
        using var browser = await AddAndSignInAsync(username, "Viewer", mustChange: true);

        var answer = await browser.ChangePasswordAsync(current, wanted);

        answer.Status.ShouldBe(expected);
        answer.Detail.ShouldNotBeNullOrEmpty();
        (await browser.ReadSessionAsync()).Read("mustChangePassword").ShouldBe("True");
        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>Otherwise a session left open would let someone guess the password without a limit.</summary>
    [Fact]
    public async Task After_five_wrong_guesses_even_the_right_password_is_refused_for_a_while()
    {
        using var browser = await AddAndSignInAsync("guessed-here", "Viewer");

        var guesses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(guess => browser.ChangePasswordAsync($"guess number {guess}", NewPassword)));

        guesses.Count(answer => answer.Status == HttpStatusCode.Forbidden).ShouldBe(5);
        guesses.Count(answer => answer.Status == HttpStatusCode.TooManyRequests).ShouldBe(3);
        (await browser.ChangePasswordAsync(AppWithAdmin.Password, NewPassword)).Status
            .ShouldBe(HttpStatusCode.TooManyRequests);
        (await browser.SignInAsync("guessed-here", AppWithAdmin.Password)).Status
            .ShouldBe(HttpStatusCode.OK, "signing in has a limit of its own");
    }

    [Fact]
    public async Task No_password_is_stored_or_logged()
    {
        const string temporary = "temporary staple 1";
        const string reset = "temporary staple 2";
        const string wrong = "mistaken staple 3";
        const string chosen = "chosen staple 4";
        using var admin = await SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);
        var users = new UserList(admin);
        await users.AddAsync("secretive", password: temporary);
        await users.ResetPasswordAsync((await users.FindAsync("secretive")).Id, reset);
        using var browser = await SignInAsync("secretive", reset);
        await browser.ChangePasswordAsync(wrong, chosen);
        (await browser.ChangePasswordAsync(reset, chosen)).Status.ShouldBe(HttpStatusCode.NoContent);

        var stored = await fixture.Postgres.DumpAsync();

        stored.ShouldContain("secretive");
        stored.ShouldNotContain("staple");
        fixture.App.Log.ShouldNotContain(entry => $"{entry.Message} {entry.Exception}".Contains("staple"));
    }

    private async Task<Browser> AddAndSignInAsync(string username, string role, bool mustChange = false)
    {
        await fixture.AddUserAsync(username, role);
        await fixture.Postgres.QueryAsync(
            $"""UPDATE "Users" SET "MustChangePassword" = {mustChange} WHERE "Username" = '{username}'""");
        return await SignInAsync(username, AppWithAdmin.Password);
    }

    private async Task<Browser> SignInAsync(string username, string password)
    {
        var browser = new Browser(fixture.App);
        (await browser.SignInAsync(username, password)).Status.ShouldBe(HttpStatusCode.OK);
        return browser;
    }

    private Task<string> ReadAuditAsync(string username) =>
        fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "AffectedUsername", "Result", "Detail")
            FROM "AuditEntries" WHERE "Username" = '{username}' AND "Action" = 'ChangePassword' ORDER BY "Id"
            """);
}
