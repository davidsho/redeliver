using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Sets up, signs in and signs out as the page does, and moves time on for sessions and attempts.</summary>
public sealed class AccountDriver(RedeliverApp app, PostgresServer postgres) : IDisposable
{
    private const string Password = "correct horse battery";
    private const string WrongPassword = "wrong horse battery";

    private readonly Browser _browser = new(app);
    private readonly List<Answer> _failures = [];

    private Answer? _setup;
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

    public Task SignOutAsync() => _browser.SignOutAsync();

    public async Task FailToSignInAsync(string username) =>
        _failures.Add(await _browser.SignInAsync(username, WrongPassword));

    /// <summary>Makes everything recorded so far that much older.</summary>
    public Task LetMinutesPassAsync(int minutes) =>
        postgres.QueryAsync(
            $"""
            UPDATE "Sessions" SET "LastUsedAt" = "LastUsedAt" - interval '{minutes} minutes';
            UPDATE "AuditEntries" SET "At" = "At" - interval '{minutes} minutes';
            """);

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

    public void AssertSetupRefused(HttpStatusCode status, string reason)
    {
        _setup!.Status.ShouldBe(status, "The setup should have been refused");
        _setup.Detail.ShouldNotBeNull().ShouldContain(reason);
    }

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

    public async Task AssertSignInAsync(string username, bool isAllowed) =>
        (await _browser.SignInAsync(username, Password)).Status.ShouldBe(
            isAllowed ? HttpStatusCode.OK : HttpStatusCode.TooManyRequests,
            $"Signing in with the right password should be {(isAllowed ? "allowed" : "refused")}");

    public void Dispose() => _browser.Dispose();
}
