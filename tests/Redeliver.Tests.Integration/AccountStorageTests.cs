using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What is recorded, and what happens when the database can't be used.</summary>
public sealed class AccountStorageTests : IAsyncLifetime
{
    private readonly AppWithAdmin _fixture = new();

    private PostgresDatabase Postgres => _fixture.Postgres;

    public ValueTask InitializeAsync() => _fixture.InitializeAsync();

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task Accounts_and_sessions_survive_a_restart()
    {
        using var browser = new Browser(_fixture.App);
        var cookie = (await SignInAsync(browser)).SetCookie!.Split(';')[0];

        await using var restarted = await RedeliverApp.StartNewAsync(Postgres.ConnectionString);
        (await restarted.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        using var sameBrowser = new Browser(restarted);

        (await sameBrowser.SendAsync(HttpMethod.Get, "/api/session", headers: ("Cookie", cookie))).Status
            .ShouldBe(HttpStatusCode.OK);
        (await SignInAsync(sameBrowser)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Every_attempt_is_recorded_with_its_username_time_and_result()
    {
        using var browser = new Browser(_fixture.App);

        for (var attempt = 0; attempt < 6; attempt++)
        {
            await browser.SignInAsync("Nobody", "wrong horse battery");
        }

        await SignInAsync(browser);
        await browser.SignOutAsync();

        (await Postgres.ReadAuditAsync()).ShouldBe(
        [
            "SetUp admin Succeeded",
            .. Enumerable.Repeat("SignIn Nobody Failed", 5),
            "SignIn Nobody Refused",
            "SignIn admin Succeeded",
            "SignOut admin Succeeded"
        ]);
        (await Postgres.QueryAsync(
            """SELECT count(*) FROM "AuditEntries" WHERE "At" NOT BETWEEN now() - interval '5 minutes' AND now() + interval '5 minutes' """))
            .ShouldBe("0");
    }

    [Theory]
    [InlineData("INSERT")]
    [InlineData("UPDATE")]
    public async Task A_sign_in_that_cannot_be_recorded_is_refused(string failingStatement)
    {
        await Postgres.QueryAsync(
            $"""
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE {failingStatement} ON "AuditEntries" EXECUTE FUNCTION fail();
            """);
        using var browser = new Browser(_fixture.App);

        var answer = await SignInAsync(browser);

        answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        answer.SetCookie.ShouldBeNull();
        (await Postgres.QueryAsync("""SELECT count(*) FROM "Sessions" """)).ShouldBe("0");
    }

    [Fact]
    public async Task A_sign_in_that_fails_while_deleting_old_sessions_leaves_no_session_behind()
    {
        await Postgres.QueryAsync(
            """
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE DELETE ON "Sessions" EXECUTE FUNCTION fail();
            """);
        using var browser = new Browser(_fixture.App);

        (await SignInAsync(browser)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await Postgres.QueryAsync("""SELECT count(*) FROM "Sessions" """)).ShouldBe("0");
    }

    [Fact]
    public async Task Without_the_database_a_signed_in_user_still_sees_why_and_carries_on_once_it_returns()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        using var browser = new Browser(app);
        await browser.SetUpAsync(await app.ReadSetupCodeAsync(), AppWithAdmin.Admin, AppWithAdmin.Password);
        (await SignInAsync(browser)).Status.ShouldBe(HttpStatusCode.OK);

        await postgres.StopAsync();

        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await browser.SendAsync(HttpMethod.Get, "/api/connection")).Status.ShouldBe(HttpStatusCode.OK);
        await postgres.StartAsync();
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_database_prepared_by_a_newer_version_is_not_written_to()
    {
        await Postgres.QueryAsync(
            """INSERT INTO "__EFMigrationsHistory" VALUES ('99990101000000_FromANewerVersion', '99.0.0')""");
        var before = await Postgres.ReadAuditAsync();
        using var browser = new Browser(_fixture.App);

        (await SignInAsync(browser)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await Postgres.ReadAuditAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Signing_in_deletes_sessions_that_have_ended()
    {
        using var browser = new Browser(_fixture.App);
        await SignInAsync(browser);
        await Postgres.QueryAsync("""UPDATE "Sessions" SET "LastUsedAt" = "LastUsedAt" - interval '9 hours' """);

        await SignInAsync(browser);

        (await Postgres.QueryAsync("""SELECT count(*) FROM "Sessions" """)).ShouldBe("1");
    }

    private static Task<Answer> SignInAsync(Browser browser) =>
        browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);
}
