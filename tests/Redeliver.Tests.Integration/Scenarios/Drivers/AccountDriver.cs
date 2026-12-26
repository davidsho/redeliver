using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Sets up, signs in and signs out as the page does, and moves time on for sessions and attempts.</summary>
public sealed class AccountDriver(RedeliverApp app, PostgresDatabase postgres) : IDisposable
{
    private const string Password = "correct horse battery";
    private const string WrongPassword = "wrong horse battery";
    private const string TemporaryPassword = "temporary horse battery";

    private readonly Browser _browser = new(app);
    /// <summary>The Admin works at the same time as the user, so not in the same browser.</summary>
    private readonly Browser _admin = new(app);
    /// <summary>Someone at another address than the user and the Admin.</summary>
    private readonly Browser _stranger = new(app);
    private readonly List<Answer> _failures = [];

    private Answer? _setup;
    private Answer? _change;
    private string? _sessionCookie;

    public async Task RemoveAllAccountsAsync()
    {
        // Waits until the tables exist.
        await app.ReadSetupCodeAsync();
        await postgres.QueryAsync("""TRUNCATE "Users", "Sessions", "AuditEntries" """);
    }

    public async Task SetUpWithTheCodeFromTheLogAsync(string username) =>
        _setup = await _browser.SetUpAsync(await app.ReadSetupCodeAsync(), username, Password);

    public async Task SetUpWithAWrongCodeAsync(string username) =>
        _setup = await _browser.SetUpAsync("WRONG-CODE", username, Password);

    public async Task RequireSetUpAsync(string username)
    {
        await SetUpWithTheCodeFromTheLogAsync(username);
        _setup!.Status.ShouldBe(HttpStatusCode.NoContent, "Precondition failed: the Admin should have been created");
    }

    public async Task RequireSignInAsync(string username)
    {
        var answer = await _browser.SignInAsync(username, Password);
        answer.Status.ShouldBe(HttpStatusCode.OK, $"Precondition failed: {username} should be signed in");
        _sessionCookie = answer.SetCookie!.Split(';')[0];
    }

    public async Task RequireAddedUserAsync(string admin, string username, string role)
    {
        await SignInAdminAsync(admin);
        (await new UserList(_admin).AddAsync(username, role, TemporaryPassword)).Status
            .ShouldBe(HttpStatusCode.NoContent, $"Precondition failed: {admin} should have added {username}");
    }

    public async Task SignInWithTheTemporaryPasswordAsync(string username) =>
        (await _browser.SignInAsync(username, TemporaryPassword)).Status
            .ShouldBe(HttpStatusCode.OK, $"{username} should be able to sign in with the temporary password");

    public async Task ChangeTheTemporaryPasswordAsync() =>
        (await _browser.ChangePasswordAsync(TemporaryPassword, Password)).Status
            .ShouldBe(HttpStatusCode.NoContent, "The user should be able to change the temporary password");

    public Task DisableAsync(string admin, string username) =>
        ChangeUserAsync(admin, username, (users, id) => users.DisableAsync(id));

    public Task ResetPasswordAsync(string admin, string username) =>
        ChangeUserAsync(admin, username, (users, id) => users.ResetPasswordAsync(id, TemporaryPassword));

    public Task MakeViewerAsync(string admin, string username) =>
        ChangeUserAsync(admin, username, (users, id) => users.ChangeRoleAsync(id, "viewer"));

    public async Task AssertCanSeeFailuresAsync(bool expected) =>
        (await _browser.SendAsync(HttpMethod.Get, "/api/failures")).Status.ShouldBe(
            expected ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            $"The user should {(expected ? "" : "not ")}see the failures");

    public void AssertRefusedToKeepAnAdmin()
    {
        _change!.Status.ShouldBe(HttpStatusCode.Conflict, "The change should have been refused");
        _change.Detail.ShouldNotBeNull().ShouldContain("only Admin");
    }

    public Task SignOutAsync() => _browser.SignOutAsync();

    public async Task FailToSignInAsync(string username) =>
        _failures.Add(await _browser.SignInAsync(username, WrongPassword));

    public async Task FailToSignInFromOneAddressAsync(int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            (await _stranger.SignInAsync($"nobody{attempt}", WrongPassword)).Status
                .ShouldBe(HttpStatusCode.Unauthorized, "The sign-in should have failed because of the password");
        }
    }

    /// <summary>Makes everything recorded so far that much older, and moves the app's clock on.</summary>
    public Task LetMinutesPassAsync(int minutes)
    {
        app.Clock.Advance(TimeSpan.FromMinutes(minutes));
        return postgres.QueryAsync(
            $"""
            UPDATE "Sessions" SET "LastUsedAt" = "LastUsedAt" - interval '{minutes} minutes';
            UPDATE "AuditEntries" SET "At" = "At" - interval '{minutes} minutes';
            """);
    }

    public Task UseTheSessionAsync() => _browser.ReadSessionAsync();

    public async Task AssertCanSignInAsAdminAsync(string username)
    {
        var answer = await _browser.SignInAsync(username, Password);
        answer.Status.ShouldBe(HttpStatusCode.OK, $"{username} should be able to sign in");
        answer.Read("username").ShouldBe(username);
        answer.Read("role").ShouldBe("admin");
    }

    public async Task AssertCannotSignInAsync(string username) =>
        (await _browser.SignInAsync(username, Password)).Status
            .ShouldBe(HttpStatusCode.Unauthorized, $"{username} should have no account");

    public void AssertSetupRefused(HttpStatusCode status) =>
        _setup!.Status.ShouldBe(status, "The setup should have been refused");

    public async Task AssertOldSessionDoesNotWorkAsync()
    {
        using var thief = app.CreateDefaultClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/session");
        request.Headers.Add("Cookie", _sessionCookie);
        using var answer = await thief.SendAsync(request);
        answer.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "The session should have ended when the user signed out");
    }

    public async Task AssertSignedInAsync(bool expected) =>
        (await _browser.ReadSessionAsync()).Status.ShouldBe(
            expected ? HttpStatusCode.OK : HttpStatusCode.Unauthorized,
            $"The session should have {(expected ? "continued" : "ended")}");

    public void AssertFailuresLookTheSame()
    {
        _failures.ShouldAllBe(answer => answer.Status == HttpStatusCode.Unauthorized);
        _failures.Select(answer => answer.Detail).Distinct().ShouldHaveSingleItem().ShouldNotBeNullOrEmpty();
    }

    public Task AssertSignInAsync(string username, bool isAllowed) => AssertSignInAsync(_browser, username, isAllowed);

    public Task AssertSignInFromTheSameAddressAsync(string username, bool isAllowed) =>
        AssertSignInAsync(_stranger, username, isAllowed);

    public void Dispose()
    {
        _browser.Dispose();
        _admin.Dispose();
        _stranger.Dispose();
    }

    private static async Task AssertSignInAsync(Browser browser, string username, bool isAllowed) =>
        (await browser.SignInAsync(username, Password)).Status.ShouldBe(
            isAllowed ? HttpStatusCode.OK : HttpStatusCode.TooManyRequests,
            $"Signing in with the right password should be {(isAllowed ? "allowed" : "refused")}");

    private async Task ChangeUserAsync(string admin, string username, Func<UserList, Guid, Task<Answer>> change)
    {
        await SignInAdminAsync(admin);
        var users = new UserList(_admin);
        _change = await change(users, (await users.FindAsync(username)).Id);
    }

    private async Task SignInAdminAsync(string admin) =>
        (await _admin.SignInAsync(admin, Password)).Status
            .ShouldBe(HttpStatusCode.OK, $"Precondition failed: {admin} should be signed in");
}
