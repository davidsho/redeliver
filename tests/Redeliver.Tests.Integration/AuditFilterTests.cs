using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Which entries each filter finds. They are stored directly, to control every value.</summary>
public sealed class AuditFilterTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private readonly Browser _browser = new(fixture.App);

    private AuditLog Log => new(_browser);

    public async ValueTask InitializeAsync()
    {
        await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);
        await fixture.Postgres.QueryAsync("""TRUNCATE "AuditEntries" RESTART IDENTITY""");
        await fixture.Postgres.QueryAsync("""DELETE FROM "Users" WHERE "Username" = 'Olivia'""");
        await fixture.AddUserAsync("Olivia", "Operator");
    }

    public ValueTask DisposeAsync()
    {
        _browser.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("", "1 2 3 4")]
    [InlineData("username=olivia", "1 2 4")]
    [InlineData("username=OLIVIA", "1 2 4")]
    [InlineData("username=oli", "")]
    [InlineData("username=", "1 2 3 4")]
    [InlineData("action=replay", "1 3")]
    [InlineData("action=changeRole", "4")]
    [InlineData("action=", "1 2 3 4")]
    [InlineData("from=2_HOURS_AGO", "1 2")]
    [InlineData("until=2_HOURS_AGO", "3 4")]
    [InlineData("from=3_HOURS_AGO&until=2_HOURS_AGO", "3")]
    [InlineData("username=olivia&action=replay&from=2_HOURS_AGO&until=0_HOURS_AGO", "1")]
    public async Task Filters_find_the_right_entries_alone_and_together(string filter, string expected)
    {
        var now = DateTimeOffset.UtcNow;
        await InsertAsync("Olivia", "Replay", now.AddHours(-1));
        await InsertAsync("Olivia", "SignIn", now.AddHours(-2));
        await InsertAsync("admin", "Replay", now.AddHours(-3));
        await InsertAsync("admin", "ChangeRole", now.AddHours(-4), affected: "Olivia");
        for (var hours = 0; hours <= 3; hours++)
        {
            filter = filter.Replace(
                $"{hours}_HOURS_AGO", Uri.EscapeDataString(now.AddHours(-hours).ToString("O")), StringComparison.Ordinal);
        }

        var found = (await Log.ReadAsync($"?{filter}")).Entries;

        string.Join(' ', found.Select(entry => entry.Id)).ShouldBe(expected);
    }

    [Theory]
    [InlineData("action=1")]
    [InlineData("action=replay,signIn")]
    [InlineData("action=nothing")]
    [InlineData("username=a%00b")]
    [InlineData("from=yesterday")]
    public async Task A_filter_Redeliver_cannot_understand_is_refused(string filter) =>
        (await _browser.SendAsync(HttpMethod.Get, $"/api/audit?{filter}")).Status.ShouldBe(HttpStatusCode.BadRequest);

    /// <summary>Otherwise the filter would confirm a guess at what someone typed by mistake, such as their password.</summary>
    [Fact]
    public async Task A_username_that_no_user_has_finds_nothing()
    {
        await InsertAsync("typed by mistake", "SignIn", DateTimeOffset.UtcNow);

        (await Log.ReadAsync()).Entries.ShouldHaveSingleItem().Username.ShouldBeNull();
        (await Log.ReadAsync("?username=typed%20by%20mistake")).Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Older_pages_hold_every_other_entry_once_even_of_the_same_moment()
    {
        await fixture.Postgres.QueryAsync(
            """
            INSERT INTO "AuditEntries" ("At", "Action", "Username", "NormalisedUsername", "Result")
            SELECT now() - (number / 60) * interval '1 minute', 'SignIn', 'admin', 'ADMIN', 'Succeeded'
            FROM generate_series(1, 230) AS number
            """);

        var first = await Log.ReadAsync();
        // A new one mustn't move what the next page holds.
        await InsertAsync("admin", "SignOut", DateTimeOffset.UtcNow);
        var second = await Log.ReadAsync($"?before={first.Entries[^1].Id}");
        var third = await Log.ReadAsync($"?before={second.Entries[^1].Id}");

        first.HasOlder.ShouldBeTrue();
        second.HasOlder.ShouldBeTrue();
        third.HasOlder.ShouldBeFalse();
        var all = first.Entries.Concat(second.Entries).Concat(third.Entries).ToList();
        all.Select(entry => entry.Id).Order().ShouldBe(Enumerable.Range(1, 230).Select(id => (long)id));
        all.ShouldBe(all.OrderByDescending(entry => entry.At).ThenByDescending(entry => entry.Id));
    }

    private async Task InsertAsync(string username, string action, DateTimeOffset at, string? affected = null) =>
        await fixture.Postgres.QueryAsync(
            $"""
            INSERT INTO "AuditEntries" ("At", "Action", "Username", "NormalisedUsername", "AffectedUsername", "Result")
            VALUES ('{at:O}', '{action}', '{username}', upper('{username}'), {(affected is null ? "NULL" : $"'{affected}'")}, 'Succeeded')
            """);
}
