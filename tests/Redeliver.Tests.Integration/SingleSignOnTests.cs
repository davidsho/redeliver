using System.Net;
using System.Text.Json.Nodes;
using System.Web;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Redeliver.Accounts;
using Redeliver.SingleSignOn;
using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Signing in through a real identity provider. The tests share one app and one provider, so each has people of its own.
/// </summary>
public sealed class SingleSignOnTests(AppWithSingleSignOn fixture) : IClassFixture<AppWithSingleSignOn>
{
    [Theory]
    [InlineData("viewer", AppWithSingleSignOn.Viewers)]
    [InlineData("viewer", AppWithSingleSignOn.OtherViewers, "unknown")]
    [InlineData("operator", AppWithSingleSignOn.Operators)]
    [InlineData("publisher", AppWithSingleSignOn.Publishers)]
    [InlineData("admin", AppWithSingleSignOn.Admins)]
    [InlineData("publisher", AppWithSingleSignOn.Viewers, AppWithSingleSignOn.Publishers, AppWithSingleSignOn.Operators)]
    public async Task The_highest_role_that_the_provider_gives_applies(string role, params string[] values)
    {
        var person = NewPerson($"role-{string.Join('-', values)}", values);
        using var browser = new Browser(fixture.App);

        var answer = await fixture.SignInAsync(browser, person);

        answer.Location.ShouldBe(new Uri("/", UriKind.Relative));
        var session = await browser.ReadSessionAsync();
        session.Status.ShouldBe(HttpStatusCode.OK, session.Body);
        session.Read("username").ShouldBe(person.Name);
        session.Read("role").ShouldBe(role);
        session.Read("usesSingleSignOn").ShouldBe("True");
        session.Read("mustChangePassword").ShouldBe("False");
        (await ReadAuditAsync(person.Name)).ShouldBe(
            $"SignIn|Succeeded|New user. Role: {role}", StringCompareShould.IgnoreCase);
    }

    [Theory]
    [InlineData("nobody")]
    [InlineData("other-case", "SUPPORT TEAM")]
    [InlineData("part", "Support")]
    public async Task Someone_without_a_matching_value_gets_no_user_and_no_session(string name, params string[] values)
    {
        using var browser = new Browser(fixture.App);

        var answer = await fixture.SignInAsync(browser, NewPerson(name, values), "/users");

        await AssertRefusedAsync(browser, answer, "/users", "NoRole");
        (await CountUsersAsync(name)).ShouldBe("0");
        (await ReadAuditAsync(name)).ShouldBe($"SignIn|Refused|The identity provider gives \"{name}\" no role");
    }

    /// <summary>What Entra sends for someone in more than 200 groups.</summary>
    [Theory]
    [InlineData("roles", "GroupsLeftOut")]
    [InlineData("something-else", "NoRole")]
    public async Task Someone_whose_groups_the_provider_left_out_is_told_so(string leftOut, string problem)
    {
        var name = $"left-out-{leftOut}";
        var claims = new JsonObject
        {
            ["_claim_names"] = new JsonObject { [leftOut] = "src1" },
            ["_claim_sources"] = new JsonObject { ["src1"] = new JsonObject { ["endpoint"] = "https://graph.example" } }
        };
        using var browser = new Browser(fixture.App);

        var answer = await fixture.SignInAsync(browser, NewPerson(name) with { Claims = claims });

        await AssertRefusedAsync(browser, answer, "/", problem);
        (await ReadAuditAsync(name)).ShouldStartWith("SignIn|Refused|");
    }

    [Fact]
    public async Task The_role_is_read_again_at_each_sign_in_and_applies_to_every_session()
    {
        var person = NewPerson("promoted", AppWithSingleSignOn.Viewers);
        using var first = await SignInAsync(person);
        using var second = await SignInAsync(person with { Roles = [AppWithSingleSignOn.Admins] });

        (await second.ReadSessionAsync()).Read("role").ShouldBe("admin");
        (await first.ReadSessionAsync()).Read("role").ShouldBe("admin");
        (await CountUsersAsync("promoted")).ShouldBe("1");
        (await ReadAuditAsync("promoted")).ShouldBe(
            "SignIn|Succeeded|New user. Role: Viewer\nSignIn|Succeeded|Role: Viewer to Admin");
    }

    [Fact]
    public async Task Someone_who_has_lost_their_role_is_refused_and_loses_their_other_sessions()
    {
        var person = NewPerson("moved-on", AppWithSingleSignOn.Operators);
        using var earlier = await SignInAsync(person);
        using var browser = new Browser(fixture.App);

        var answer = await fixture.SignInAsync(browser, person with { Roles = [] });

        await AssertRefusedAsync(browser, answer, "/", "NoRole");
        (await earlier.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await ReadAuditAsync("moved-on")).ShouldEndWith("SignIn|Refused|The identity provider gives \"moved-on\" no role");
    }

    [Fact]
    public async Task An_Admin_can_only_disable_someone_who_uses_single_sign_on()
    {
        var person = NewPerson("managed", AppWithSingleSignOn.Viewers);
        using var browser = await SignInAsync(person);
        using var admin = await SignInAsAdminAsync();
        var users = new UserList(admin);
        var listed = await users.FindAsync("managed");
        listed.UsesSingleSignOn.ShouldBeTrue();
        (await users.FindAsync(AppWithAdmin.Admin)).UsesSingleSignOn.ShouldBeFalse();

        Answer[] refused = [await users.ChangeRoleAsync(listed.Id, "admin"), await users.ResetPasswordAsync(listed.Id)];
        refused.ShouldAllBe(answer => answer.Status == HttpStatusCode.Conflict && answer.Detail!.Contains("identity provider"));
        (await browser.ReadSessionAsync()).Read("role").ShouldBe("viewer");

        (await users.DisableAsync(listed.Id)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
        await AssertRefusedAsync(browser, await fixture.SignInAsync(browser, person), "/", "UserDisabled");

        (await users.EnableAsync(listed.Id)).Status.ShouldBe(HttpStatusCode.NoContent);
        await fixture.SignInAsync(browser, person);
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK);
        (await ReadAuditAsync("managed")).ShouldBe(
            "SignIn|Succeeded|New user. Role: Viewer\nSignIn|Refused\nSignIn|Succeeded");
    }

    [Fact]
    public async Task Someone_who_uses_single_sign_on_has_no_password()
    {
        using var browser = await SignInAsync(NewPerson("without-password", AppWithSingleSignOn.Viewers));

        (await browser.ChangePasswordAsync("", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await browser.SignInAsync("without-password", "")).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.SignInAsync("without-password", AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task People_are_recognised_by_the_providers_ID_and_never_by_their_name()
    {
        await fixture.AddUserAsync("Same", "Admin");
        var first = NewPerson("same", AppWithSingleSignOn.Viewers);
        var second = NewPerson("SAME", AppWithSingleSignOn.Operators);

        using var firstBrowser = await SignInAsync(first);
        using var secondBrowser = await SignInAsync(second);
        using var renamed = await SignInAsync(first with { Name = "renamed" });

        (await ReadNameAndRoleAsync(firstBrowser)).ShouldBe("same-2 viewer");
        (await ReadNameAndRoleAsync(secondBrowser)).ShouldBe("SAME-3 operator");
        (await ReadNameAndRoleAsync(renamed)).ShouldBe("same-2 viewer", "it is the same person");
        using var password = new Browser(fixture.App);
        (await password.SignInAsync("same", AppWithAdmin.Password)).Read("role").ShouldBe("admin");

        static async Task<string> ReadNameAndRoleAsync(Browser browser)
        {
            var session = await browser.ReadSessionAsync();
            return $"{session.Read("username")} {session.Read("role")}";
        }
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("line\nbreak")]
    [InlineData("null\0character")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789")]
    public async Task Someone_whose_name_cannot_be_a_username_gets_another(string name)
    {
        using var browser = await SignInAsync(NewPerson(name, AppWithSingleSignOn.Viewers));

        (await browser.ReadSessionAsync()).Read("username")!.ShouldStartWith("user");
    }

    /// <summary>Without the provider's part, because the test's provider can't answer many at once.</summary>
    [Fact]
    public async Task Of_many_first_sign_ins_at_the_same_moment_one_creates_the_user()
    {
        var account = new ProviderAccount("https://login.example.com", "1", "at-once", [AppWithSingleSignOn.Viewers], false);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var request = fixture.App.Services.CreateAsyncScope();
            await request.ServiceProvider.GetRequiredService<ProviderSignIn>()
                .SignInAsync(account, new CallerAttempt(), TestContext.Current.CancellationToken);
        }));

        (await CountUsersAsync("at-once")).ShouldBe("1");
        (await fixture.Postgres.QueryAsync(
            """SELECT count(*) FROM "Sessions" JOIN "Users" ON "Id" = "UserId" WHERE "Username" = 'at-once'""")).ShouldBe("20");
    }

    [Fact]
    public async Task The_session_ends_8_hours_after_sign_in_even_if_it_is_in_use()
    {
        using var browser = await SignInAsync(NewPerson("busy", AppWithSingleSignOn.Viewers));

        await LetMinutesPassAsync(240);
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK);
        await LetMinutesPassAsync(239);
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK);
        await LetMinutesPassAsync(1);
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);

        // What nobody can use any more is deleted when anyone signs in.
        using var other = await SignInAsync(NewPerson("someone-else", AppWithSingleSignOn.Viewers));
        (await fixture.Postgres.QueryAsync(
            """SELECT count(*) FROM "Sessions" JOIN "Users" ON "Id" = "UserId" WHERE "Username" = 'busy'""")).ShouldBe("0");

        Task LetMinutesPassAsync(int minutes) => fixture.Postgres.QueryAsync(
            $"""
            UPDATE "Sessions" SET "LastUsedAt" = "LastUsedAt" - interval '{minutes} minutes',
                "EndsAt" = "EndsAt" - interval '{minutes} minutes'
            WHERE "UserId" = (SELECT "Id" FROM "Users" WHERE "Username" = 'busy')
            """);
    }

    [Fact]
    public async Task The_audit_log_shows_who_uses_single_sign_on_and_never_takes_a_stranger_for_a_user()
    {
        using var known = await SignInAsync(NewPerson("audited", AppWithSingleSignOn.Viewers));
        using var stranger = new Browser(fixture.App);
        await fixture.SignInAsync(stranger, NewPerson("audited"));
        await fixture.SignInAsync(stranger, NewPerson(AppWithAdmin.Admin));
        using var admin = await SignInAsAdminAsync();

        var entries = (await new AuditLog(admin).ReadAsync()).Entries.Take(4).Reverse()
            .Select(entry => (entry.Action, entry.Username, entry.UsesSingleSignOn, entry.Result, entry.Detail));

        entries.ShouldBe(
        [
            ("signIn", "audited", true, "succeeded", "New user. Role: Viewer"),
            ("signIn", null, false, "refused", "The identity provider gives \"audited\" no role"),
            ("signIn", null, false, "refused", "The identity provider gives \"admin\" no role"),
            ("signIn", "admin", false, "succeeded", null)
        ]);
        (await new AuditLog(admin).ReadAsync("?username=audited")).Entries.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_sign_in_that_cannot_be_recorded_creates_no_user_and_no_session()
    {
        await fixture.Postgres.QueryAsync(
            """
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE INSERT ON "AuditEntries" FOR EACH ROW
                WHEN (NEW."Username" = 'unrecorded') EXECUTE FUNCTION fail();
            """);
        using var browser = new Browser(fixture.App);

        var answer = await fixture.SignInAsync(browser, NewPerson("unrecorded", AppWithSingleSignOn.Viewers));

        await AssertRefusedAsync(browser, answer, "/", "DatabaseUnavailable");
        (await CountUsersAsync("unrecorded")).ShouldBe("0");
    }

    [Theory]
    [InlineData("/failures/7?stream=ORDERS&subject=orders.%3E&show=message", true)]
    [InlineData("/", true)]
    [InlineData("https://evil.example/", false)]
    [InlineData("//evil.example/", false)]
    [InlineData("/\\evil.example/", false)]
    [InlineData("/\t/evil.example/", false)]
    [InlineData("\\\\evil.example", false)]
    [InlineData("evil.example", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("~/evil", false)]
    [InlineData("/caf\u00e9", false)]
    [InlineData("", false)]
    public async Task People_arrive_at_the_address_they_first_opened_unless_it_is_on_another_site(string address, bool isFollowed)
    {
        using var browser = new Browser(fixture.App);

        var answer = await fixture.SignInAsync(browser, NewPerson("returning", AppWithSingleSignOn.Viewers), address);

        answer.Status.ShouldBe(HttpStatusCode.Redirect);
        answer.Location!.OriginalString.ShouldBe(isFollowed ? address : "/");
    }

    [Theory]
    [InlineData("state")]
    [InlineData("code")]
    public async Task A_changed_answer_is_refused(string changed)
    {
        using var browser = new Browser(fixture.App);
        var answer = await fixture.GetAnswerAsync(browser, NewPerson("changed", AppWithSingleSignOn.Viewers));

        // Not the last character, because some of its bits mean nothing.
        var refused = await browser.OpenAsync(Change(answer, changed, value => $"{value[..10]}{(value[10] == 'A' ? 'B' : 'A')}{value[11..]}"));

        await AssertRefusedAsync(browser, refused, "/", "AnswerRefused");
        (await CountUsersAsync("changed")).ShouldBe("0");
    }

    [Theory]
    [InlineData("state")]
    [InlineData("code")]
    public async Task An_answer_with_something_missing_is_refused(string missing)
    {
        using var browser = new Browser(fixture.App);
        var answer = await fixture.GetAnswerAsync(browser, NewPerson("missing", AppWithSingleSignOn.Viewers));

        await AssertRefusedAsync(browser, await browser.OpenAsync(Change(answer, missing, _ => null)), "/", "AnswerRefused");
    }

    /// <summary>Someone could otherwise make another person sign in as them, or use a link found in a history.</summary>
    [Fact]
    public async Task An_answer_is_refused_in_another_browser_and_when_it_is_repeated()
    {
        using var browser = new Browser(fixture.App);
        using var other = new Browser(fixture.App);
        await other.StartSingleSignOnAsync();
        var answer = await fixture.GetAnswerAsync(browser, NewPerson("repeated", AppWithSingleSignOn.Viewers));

        await AssertRefusedAsync(other, await other.OpenAsync(answer), "/", "AnswerRefused");
        (await browser.OpenAsync(answer)).SetCookie.ShouldNotBeNull();
        var repeated = await browser.OpenAsync(answer);

        repeated.SetCookie.ShouldBeNull();
        repeated.Location!.OriginalString.ShouldBe("/#sign-in-problem=AnswerRefused");
    }

    /// <summary>The browser deletes the cookies of the sign-in once they have been used, but someone could keep a copy.</summary>
    [Fact]
    public async Task A_repeated_answer_is_refused_even_with_a_copy_of_the_cookies()
    {
        using var client = fixture.App.CreateDefaultClient();
        using var start = await client.GetAsync("/api/single-sign-on", TestContext.Current.CancellationToken);
        var cookies = start.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0]);
        var answer = await fixture.Provider.SignInAsync(start.Headers.Location!, NewPerson("copied", AppWithSingleSignOn.Viewers));

        (await OpenAsync()).ShouldBe("/");
        (await OpenAsync()).ShouldBe("/#sign-in-problem=AnswerRefused");

        async Task<string> OpenAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, answer.PathAndQuery);
            request.Headers.Add("Cookie", string.Join("; ", cookies));
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            return response.Headers.Location!.OriginalString;
        }
    }

    [Fact]
    public async Task After_many_refused_answers_an_address_must_wait()
    {
        using var stranger = new Browser(fixture.App);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            (await stranger.SendAsync(HttpMethod.Get, "/api/single-sign-on/callback?code=a&state=b"))
                .Location!.OriginalString.ShouldBe("/#sign-in-problem=AnswerRefused");
        }

        (await stranger.SendAsync(HttpMethod.Get, "/api/single-sign-on/callback?code=a&state=b"))
            .Location!.OriginalString.ShouldBe("/#sign-in-problem=TooManyAttempts");
        var answer = await fixture.SignInAsync(stranger, NewPerson("limited", AppWithSingleSignOn.Viewers));

        await AssertRefusedAsync(stranger, answer, "/", "TooManyAttempts");
        (await ReadAuditAsync("limited")).ShouldBeEmpty();
    }

    /// <summary>
    /// The provider answers in the address, but the handler also reads a form. An error in it can hold any text, which
    /// must be neither taken for the provider's nor kept.
    /// </summary>
    [Theory]
    [InlineData("?code=a", "error")]
    [InlineData("?code=", "code")]
    public async Task An_answer_that_never_reaches_the_provider_counts_as_refused(string query, string field)
    {
        using var stranger = new Browser(fixture.App);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            (await SendFormAsync($"{attempt}")).ShouldBe("/#sign-in-problem=AnswerRefused");
        }

        (await SendFormAsync("20")).ShouldBe("/#sign-in-problem=TooManyAttempts");
        fixture.App.Log.ShouldNotContain(
            entry => entry.Category == typeof(IdentityProviderCheck).FullName && entry.Level >= LogLevel.Warning,
            "nothing is wrong with the provider");

        // Each with a state of its own, because the handler accepts one only once.
        async Task<string> SendFormAsync(string text)
        {
            var start = await stranger.StartSingleSignOnAsync();
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["state"] = HttpUtility.ParseQueryString(start.Location!.Query)["state"]!,
                [field] = field == "error" ? $"made-up-{text}" : ""
            });
            return (await stranger.SendAsync(HttpMethod.Post, $"/api/single-sign-on/callback{query}", form))
                .Location!.OriginalString;
        }
    }

    [Fact]
    public async Task Behind_a_proxy_the_provider_answers_to_the_address_that_people_use()
    {
        await using var app = new RedeliverApp(
            fixture.App.Nats, postgres: fixture.Postgres.ConnectionString, isBehindProxy: true,
            singleSignOn: AppWithSingleSignOn.VariablesFor(fixture.Provider.Address, "redeliver"));
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        using var browser = new Browser(app);

        var start = await browser.SendAsync(
            HttpMethod.Get, "/api/single-sign-on", body: null, ("Host", "redeliver.company.test"), ("X-Forwarded-Proto", "https"));

        var query = HttpUtility.ParseQueryString(start.Location!.Query);
        query["redirect_uri"].ShouldBe("https://redeliver.company.test/api/single-sign-on/callback");
        query["response_type"].ShouldBe("code");
        query["code_challenge_method"].ShouldBe("S256");
        // The fixture disposes it.
        await app.StopAsync();
    }

    [Theory]
    [InlineData("GET", "/signout-oidc")]
    [InlineData("GET", "/signout-callback-oidc")]
    public async Task The_handlers_own_addresses_for_signing_out_are_not_there(string method, string path)
    {
        using var browser = new Browser(fixture.App);

        (await browser.SendAsync(new HttpMethod(method), path)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    private static Person NewPerson(string name, params string[] roles) => new(Guid.NewGuid().ToString(), name, roles);

    private static Uri Change(Uri address, string parameter, Func<string, string?> change)
    {
        var query = HttpUtility.ParseQueryString(address.Query);
        var changed = change(query[parameter]!);
        query.Remove(parameter);
        if (changed is not null)
        {
            query[parameter] = changed;
        }

        return new UriBuilder(address) { Query = query.ToString() }.Uri;
    }

    private static async Task AssertRefusedAsync(Browser browser, Answer answer, string address, string problem)
    {
        answer.Status.ShouldBe(HttpStatusCode.Redirect, answer.Body);
        answer.Location!.OriginalString.ShouldBe($"{address}#sign-in-problem={problem}");
        answer.SetCookie.ShouldBeNull();
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task<Browser> SignInAsync(Person person)
    {
        var browser = new Browser(fixture.App);
        var answer = await fixture.SignInAsync(browser, person);
        answer.SetCookie.ShouldNotBeNull($"{answer.Location}");
        return browser;
    }

    private async Task<Browser> SignInAsAdminAsync()
    {
        var admin = new Browser(fixture.App);
        (await admin.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        return admin;
    }

    private Task<string> CountUsersAsync(string username) =>
        fixture.Postgres.QueryAsync($"""SELECT count(*) FROM "Users" WHERE "Username" = '{username}'""");

    private Task<string> ReadAuditAsync(string username) =>
        fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "Action", "Result", "Detail")
            FROM "AuditEntries" WHERE "Username" = '{username}' ORDER BY "Id"
            """);
}
