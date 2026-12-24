using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What an Admin reads in the audit log after people have used Redeliver.</summary>
public sealed class AuditTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private readonly Browser _admin = new(fixture.App);

    private AuditLog Log => new(_admin);

    public async ValueTask InitializeAsync() =>
        (await _admin.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

    public ValueTask DisposeAsync()
    {
        _admin.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task An_Admin_sees_who_did_what_when_and_the_result_newest_first()
    {
        await using var services = new Services(fixture.App.Nats);
        await services.CreateStreamAsync("SEEN");
        var id = await fixture.AddFailureAsync("SEEN", "SEEN.a");
        await fixture.AddUserAsync("olivia", "Operator");
        using var olivia = new Browser(fixture.App);
        var start = DateTimeOffset.UtcNow;

        await olivia.SignInAsync("olivia", "wrong horse battery");
        await olivia.SignInAsync("olivia", AppWithAdmin.Password);
        await new FailureList(olivia).ReplayAsync(id);
        var users = new UserList(_admin);
        await users.ChangeRoleAsync((await users.FindAsync("olivia")).Id, "viewer");

        var entries = (await Log.ReadAsync("?username=olivia")).Entries;
        entries.Select(entry => (entry.Username, entry.Action, entry.Result, entry.Detail)).ShouldBe(
        [
            ("admin", "changeRole", "succeeded", "Operator to Viewer"),
            ("olivia", "replay", "succeeded", "Stored in SEEN at sequence 1"),
            ("olivia", "signIn", "succeeded", null),
            ("olivia", "signIn", "failed", null)
        ]);
        entries[0].AffectedUsername.ShouldBe("olivia");
        entries[1].Subject.ShouldBe("SEEN.a");
        entries.ShouldAllBe(entry => entry.At >= start && entry.At <= DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task A_replay_names_its_failure_and_says_whether_it_still_exists()
    {
        await using var services = new Services(fixture.App.Nats);
        await services.CreateStreamAsync("KEPT");
        var id = await fixture.AddFailureAsync("KEPT", "KEPT.a");
        await new FailureList(_admin).ReplayAsync(id);

        var before = await ReadReplayAsync();
        // Past its time, but not deleted yet, so opening it would already say that there is no such failure.
        await fixture.Postgres.QueryAsync($"""UPDATE "Failures" SET "AnnouncedAt" = now() - interval '31 days' WHERE "Id" = {id}""");
        var expired = await ReadReplayAsync();
        await fixture.Postgres.QueryAsync($"""DELETE FROM "Failures" WHERE "Id" = {id}""");
        var deleted = await ReadReplayAsync();

        before.IsFailureKept.ShouldBeTrue();
        before.FailureId.ShouldBe(id);
        expired.ShouldBe(before with { IsFailureKept = false });
        deleted.ShouldBe(before with { IsFailureKept = false });

        async Task<ReportedEntry> ReadReplayAsync() =>
            (await Log.ReadAsync("?action=replay")).Entries.Single(entry => entry.FailureId == id);
    }

    [Fact]
    public async Task An_action_that_was_never_finished_has_an_unknown_result()
    {
        await fixture.AddUserAsync("interrupted", "Viewer");
        // Leaves behind what stopping the app at this moment would.
        await fixture.Postgres.QueryAsync(
            """
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'Stopped'; END $$;
            CREATE TRIGGER fail BEFORE UPDATE ON "AuditEntries" FOR EACH ROW
                WHEN (NEW."Username" = 'interrupted') EXECUTE FUNCTION fail();
            """);
        using var browser = new Browser(fixture.App);
        (await browser.SignInAsync("interrupted", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        var entry = (await Log.ReadAsync("?username=interrupted")).Entries.ShouldHaveSingleItem();

        entry.Action.ShouldBe("signIn");
        entry.Result.ShouldBe("unknown");
    }

    /// <summary>People type a password or setup code into the wrong field, and the entry keeps the username as entered.</summary>
    [Fact]
    public async Task The_log_shows_no_password_setup_code_or_message_body()
    {
        const string body = "body-to-hide";
        const string first = "first horse battery";
        const string second = "second horse battery";
        await using var services = new Services(fixture.App.Nats);
        await services.CreateStreamAsync("SECRET");
        var id = await fixture.AddFailureAsync("SECRET", "SECRET.a", $"'{body}'");
        var code = await fixture.App.ReadSetupCodeAsync();
        var users = new UserList(_admin);
        using var browser = new Browser(fixture.App);

        await browser.SetUpAsync(code, code, first);
        await users.AddAsync("secretive", password: first);
        await browser.SignInAsync(first, first);
        await browser.SignInAsync("secretive", first);
        await browser.ChangePasswordAsync(first, second);
        await users.ResetPasswordAsync((await users.FindAsync("secretive")).Id, first);
        await new FailureList(_admin).ReplayAsync(id);
        var log = (await _admin.SendAsync(HttpMethod.Get, "/api/audit")).Body;

        foreach (var secret in new[] { body, first, second, code })
        {
            log.ShouldNotContain(secret, Case.Insensitive);
        }

        (await Log.ReadAsync()).Entries.Where(entry => entry.Username is null)
            .Select(entry => (entry.Action, entry.Result)).ShouldBe([("signIn", "failed"), ("setUp", "refused")]);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task No_request_changes_or_deletes_an_entry(string method)
    {
        var entry = (await Log.ReadAsync()).Entries[0];

        foreach (var path in new[] { "/api/audit", $"/api/audit/{entry.Id}" })
        {
            (await _admin.SendAsync(new HttpMethod(method), path, new { result = "failed" })).Status
                .ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        }

        (await Log.ReadAsync()).Entries.ShouldContain(entry);
    }
}
