using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Someone must always be able to manage users. Each test has an app of its own, because it counts its Admins.</summary>
public sealed class LastAdminTests : IAsyncLifetime
{
    private readonly AppWithAdmin _fixture = new();

    public ValueTask InitializeAsync() => _fixture.InitializeAsync();

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task The_last_enabled_Admin_keeps_their_role_and_stays_enabled()
    {
        using var admin = await SignInAsync(AppWithAdmin.Admin);
        var users = new UserList(admin);
        await _fixture.AddUserAsync("disabled-admin", "Admin");
        await users.DisableAsync((await users.FindAsync("disabled-admin")).Id);
        await _fixture.AddUserAsync("publisher", "Publisher");
        var id = (await users.FindAsync(AppWithAdmin.Admin)).Id;

        Answer[] answers = [await users.DisableAsync(id), await users.ChangeRoleAsync(id, "publisher")];

        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.Conflict);
        var last = await users.FindAsync(AppWithAdmin.Admin);
        (last.Role, last.IsDisabled).ShouldBe(("admin", false));
        (await users.ResetPasswordAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent, "an Admin remains");
    }

    /// <summary>The provider can take the role away from the other one at any time.</summary>
    [Fact]
    public async Task An_Admin_who_uses_single_sign_on_does_not_count_as_another()
    {
        using var admin = await SignInAsync(AppWithAdmin.Admin);
        await _fixture.Postgres.QueryAsync(
            """
            INSERT INTO "Users" ("Id", "Username", "NormalisedUsername", "Issuer", "Subject", "Role")
            VALUES (gen_random_uuid(), 'olivia', 'OLIVIA', 'https://login.example.com', '1', 'Admin')
            """);
        var users = new UserList(admin);
        var id = (await users.FindAsync(AppWithAdmin.Admin)).Id;

        (await users.DisableAsync(id)).Status.ShouldBe(HttpStatusCode.Conflict);
        (await users.ChangeRoleAsync(id, "viewer")).Status.ShouldBe(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("role")]
    public async Task Two_Admins_who_remove_each_other_at_the_same_moment_leave_one(string change)
    {
        await _fixture.AddUserAsync("other", "Admin");
        for (var round = 0; round < 10; round++)
        {
            using var admin = await SignInAsync(AppWithAdmin.Admin);
            using var other = await SignInAsync("other");
            var listed = await new UserList(admin).ReadAsync();

            await Task.WhenAll(RemoveAsync(admin, "other"), RemoveAsync(other, AppWithAdmin.Admin));

            (await _fixture.Postgres.QueryAsync(
                """SELECT count(*) FROM "Users" WHERE "Role" = 'Admin' AND NOT "IsDisabled" """)).ShouldBe("1");
            await _fixture.Postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Admin', "IsDisabled" = false""");

            Task<Answer> RemoveAsync(Browser by, string username)
            {
                var id = listed.Single(user => user.Username == username).Id;
                var users = new UserList(by);
                return change == "disable" ? users.DisableAsync(id) : users.ChangeRoleAsync(id, "viewer");
            }
        }
    }

    private async Task<Browser> SignInAsync(string username)
    {
        var browser = new Browser(_fixture.App);
        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        return browser;
    }
}
