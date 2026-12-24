using System.Net;
using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

using Redeliver.Accounts;
using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class SessionTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>
{
    [Theory]
    [InlineData("GET", "/api/session")]
    [InlineData("DELETE", "/api/session")]
    [InlineData("GET", "/api/failures")]
    [InlineData("GET", "/api/failures/counts")]
    [InlineData("GET", "/api/streams")]
    [InlineData("GET", "/api/no-such-request")]
    [InlineData("POST", "/api/no-such-request")]
    public async Task Without_a_valid_session_a_request_gets_401(string method, string path)
    {
        using var browser = new Browser(fixture.App);

        (await browser.SendAsync(new HttpMethod(method), path)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.SendAsync(new HttpMethod(method), path, headers: ("Cookie", "redeliver-session=made-up"))).Status
            .ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/api/connection")]
    [InlineData("/api/setup")]
    public async Task The_page_and_what_it_needs_before_sign_in_work_without_a_session(string path)
    {
        using var browser = new Browser(fixture.App);

        (await browser.SendAsync(HttpMethod.Get, path)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Operator")]
    [InlineData("Publisher")]
    public async Task Every_role_can_sign_in_whatever_the_case_of_the_username(string role)
    {
        await fixture.AddUserAsync($"a-{role}", role);
        using var browser = new Browser(fixture.App);

        (await browser.SignInAsync($"A-{role.ToUpperInvariant()}", AppWithAdmin.Password)).Status
            .ShouldBe(HttpStatusCode.OK);

        var session = await browser.ReadSessionAsync();
        session.Read("username").ShouldBe($"a-{role}");
        session.Read("role").ShouldBe(role.ToLowerInvariant());
    }

    [Fact]
    public async Task A_page_that_refreshes_by_itself_does_not_keep_the_session_from_ending()
    {
        await fixture.AddUserAsync("away", "Viewer");
        using var browser = new Browser(fixture.App);
        await browser.SignInAsync("away", AppWithAdmin.Password);
        await LetHoursPassAsync(5);

        (await browser.SendAsync(HttpMethod.Get, "/api/failures", headers: ("Redeliver-Automatic", "true"))).Status
            .ShouldBe(HttpStatusCode.OK);
        await LetHoursPassAsync(4);

        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);

        Task LetHoursPassAsync(int hours) => fixture.Postgres.QueryAsync(
            $"""
            UPDATE "Sessions" SET "LastUsedAt" = "LastUsedAt" - interval '{hours} hours'
            WHERE "UserId" = (SELECT "Id" FROM "Users" WHERE "Username" = 'away')
            """);
    }

    [Fact]
    public async Task Each_role_may_do_what_the_ones_before_it_may()
    {
        var authorization = fixture.App.Services.GetRequiredService<IAuthorizationService>();
        foreach (var held in Enum.GetValues<Role>())
        {
            var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, held.ToString())], "test"));
            var allowed = new List<Role>();
            foreach (var needed in Enum.GetValues<Role>())
            {
                if ((await authorization.AuthorizeAsync(user, RoleRequirement.PolicyFor(needed))).Succeeded)
                {
                    allowed.Add(needed);
                }
            }

            allowed.ShouldBe(Enum.GetValues<Role>().Take((int)held + 1));
        }
    }

    [Fact]
    public async Task Many_guesses_at_the_same_time_get_no_more_than_five_tries()
    {
        // From different addresses, because those from one address take turns.
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(async guess =>
        {
            using var browser = new Browser(fixture.App);
            return await browser.SignInAsync("guessed", $"guess number {guess}");
        }));

        answers.Count(answer => answer.Status == HttpStatusCode.Unauthorized).ShouldBe(5);
        answers.Count(answer => answer.Status == HttpStatusCode.TooManyRequests).ShouldBe(15);
    }

    [Fact]
    public async Task The_cookie_is_kept_from_scripts_and_other_websites_and_from_HTTP_when_HTTPS_is_used()
    {
        using var browser = new Browser(fixture.App);
        using var https = fixture.App.CreateDefaultClient(new Uri("https://localhost"));

        var cookie = (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).SetCookie.ShouldNotBeNull();
        using var content = new StringContent(
            $$"""{"username":"{{AppWithAdmin.Admin}}","password":"{{AppWithAdmin.Password}}"}""",
            System.Text.Encoding.UTF8, "application/json");
        using var secure = await https.PostAsync("/api/session", content, TestContext.Current.CancellationToken);

        cookie.ShouldContain("httponly");
        cookie.ShouldContain("samesite=strict");
        cookie.ShouldNotContain("secure");
        secure.Headers.GetValues("Set-Cookie").Single().ShouldContain("secure");
    }

    /// <summary>A website on another port of the same machine counts as the same site, so the browser sends the cookie.</summary>
    [Theory]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    [InlineData("Origin", "https://evil.example")]
    [InlineData("Origin", "http://localhost:3000")]
    [InlineData("Origin", "null")]
    public async Task A_change_sent_from_another_website_is_refused(string header, string value)
    {
        using var browser = new Browser(fixture.App);
        await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);

        (await browser.SendAsync(HttpMethod.Delete, "/api/session", headers: (header, value))).Status
            .ShouldBe(HttpStatusCode.Forbidden);

        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK, "the user should still be signed in");
    }

    [Theory]
    [InlineData("Sec-Fetch-Site", "same-origin")]
    [InlineData("Origin", "http://localhost")]
    public async Task A_change_sent_from_the_page_itself_is_accepted(string header, string value)
    {
        using var browser = new Browser(fixture.App);
        await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);

        (await browser.SendAsync(HttpMethod.Delete, "/api/session", headers: (header, value))).Status
            .ShouldBe(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"username":null,"password":"x"}""")]
    [InlineData("""{"username":"\ud800","password":"x"}""")]
    [InlineData("not JSON")]
    public async Task A_malformed_sign_in_gets_400(string body)
    {
        using var client = fixture.App.CreateClient();
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var answer = await client.PostAsync("/api/session", content, TestContext.Current.CancellationToken);

        answer.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
