using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class AccountSetupTests
{
    private const string Password = "correct horse battery";

    [Fact]
    public async Task Only_a_code_from_this_start_creates_the_first_Admin_and_only_once()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        string previousCode;
        await using (var previous = await RedeliverApp.StartNewAsync(postgres.ConnectionString))
        {
            previousCode = await previous.ReadSetupCodeAsync();
        }

        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        var code = await app.ReadSetupCodeAsync();
        using var browser = new Browser(app);

        code.ShouldNotBe(previousCode);
        (await browser.ReadSetupAsync()).Read("needed").ShouldBe("True");
        (await browser.SetUpAsync("WRONG-CODE", "david", Password)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await browser.SetUpAsync(previousCode, "david", Password)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await postgres.QueryAsync("""SELECT count(*) FROM "Users" """)).ShouldBe("0");

        (await browser.SetUpAsync(code, "david", Password)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await browser.ReadSetupAsync()).Read("needed").ShouldBe("False");
        (await browser.SetUpAsync(code, "someone-else", Password)).Status.ShouldBe(HttpStatusCode.Conflict);

        (await postgres.QueryAsync("""SELECT "Username", "Role" FROM "Users" """)).ShouldBe("david|Admin");
        (await postgres.ReadAuditAsync()).ShouldBe(
        [
            "SetUp david Failed", "SetUp david Failed", "SetUp david Succeeded", "SetUp someone-else Refused"
        ]);
    }

    [Fact]
    public async Task Once_an_Admin_exists_a_restart_prints_no_code()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using (var first = await RedeliverApp.StartNewAsync(postgres.ConnectionString))
        {
            using var browser = new Browser(first);
            await browser.SetUpAsync(await first.ReadSetupCodeAsync(), "david", Password);
        }

        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        await app.WaitForLogAsync(RedeliverApp.SetupCodeCategory, entry => entry.Message == "Redeliver has an Admin");

        app.Log.ShouldNotContain(entry => entry.Message.Contains("setup code"));
    }

    [Fact]
    public async Task Requests_at_the_same_time_with_the_same_code_create_one_Admin()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        var code = await app.ReadSetupCodeAsync();

        // From different addresses, because those from one address take turns.
        var answers = await Task.WhenAll(Enumerable.Range(1, 8).Select(async number =>
        {
            using var browser = new Browser(app);
            return await browser.SetUpAsync(code, $"admin{number}", Password);
        }));

        answers.Count(answer => answer.Status == HttpStatusCode.NoContent).ShouldBe(1);
        answers.Count(answer => answer.Status == HttpStatusCode.Conflict).ShouldBe(7);
        (await postgres.QueryAsync("""SELECT count(*) FROM "Users" """)).ShouldBe("1");
    }

    [Theory]
    [InlineData("david", "elevenchars")]
    [InlineData("  ", Password)]
    [InlineData("da\u0000vid", Password)]
    public async Task An_account_Redeliver_cannot_accept_is_refused_with_the_reason(string username, string password)
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        var code = await app.ReadSetupCodeAsync();
        using var browser = new Browser(app);

        var answer = await browser.SetUpAsync(code, username, password);

        answer.Status.ShouldBe(HttpStatusCode.BadRequest);
        answer.Detail.ShouldNotBeNullOrEmpty();
        (await browser.SetUpAsync(code, "david", "twelve chars")).Status.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_password_may_have_1000_characters_of_any_kind()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        var code = await app.ReadSetupCodeAsync();
        var longest = string.Concat(Enumerable.Repeat("🔑", 1000));
        using var browser = new Browser(app);

        (await browser.SetUpAsync(code, "david", longest + "x")).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await browser.SetUpAsync(code, "david", longest)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await browser.SignInAsync("david", longest)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Neither_the_password_nor_the_code_can_be_read_back()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        var code = await app.ReadSetupCodeAsync();
        using var browser = new Browser(app);

        await browser.SetUpAsync(code, "david", Password);
        var signedIn = await browser.SignInAsync("david", Password);

        signedIn.Status.ShouldBe(HttpStatusCode.OK);
        var stored = await postgres.DumpAsync();
        stored.ShouldContain("david");
        stored.ShouldNotContain(Password);
        stored.ShouldNotContain(code);
        // The session's token would let whoever reads the database use the account.
        stored.ShouldNotContain(signedIn.SetCookie.ShouldNotBeNull().Split('=', ';')[1]);
        app.Log.ShouldNotContain(entry => $"{entry.Message} {entry.Exception}".Contains(Password));
    }

    [Fact]
    public async Task Without_its_database_setup_says_so()
    {
        await using var app = await RedeliverApp.StartNewAsync();
        using var browser = new Browser(app);

        var answer = await browser.SetUpAsync("code", "david", Password);

        answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        answer.Detail.ShouldNotBeNull().ShouldContain("database");
    }
}
