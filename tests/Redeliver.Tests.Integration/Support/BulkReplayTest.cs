using System.Net;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// An Operator and the Admin, both signed in. The tests of a class share one app, so each uses a stream of its own, and
/// leaves no job running.
/// </summary>
public abstract class BulkReplayTest(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    protected const string Operator = "olivia";

    protected AppWithAdmin Fixture { get; } = fixture;

    protected Services Services { get; } = new(fixture.App.Nats);

    /// <summary>The Operator's.</summary>
    protected Browser Browser { get; } = new(fixture.App);

    protected Browser Admin { get; } = new(fixture.App);

    public async ValueTask InitializeAsync()
    {
        await Fixture.Postgres.QueryAsync($"""DELETE FROM "Users" WHERE "Username" = '{Operator}'""");
        await Fixture.AddUserAsync(Operator, "Operator");
        await SignInAsync(Browser, Operator);
        await SignInAsync(Admin, AppWithAdmin.Admin);
    }

    public async ValueTask DisposeAsync()
    {
        Browser.Dispose();
        Admin.Dispose();
        await Services.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected static async Task SignInAsync(Browser browser, string username) =>
        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

    /// <summary>Returns their IDs, oldest first.</summary>
    protected async Task<IReadOnlyList<long>> AddAsync(string stream, int count)
    {
        var ids = new List<long>();
        for (var number = 0; number < count; number++)
        {
            ids.Add(await Fixture.AddFailureAsync(stream, $"{stream}.a"));
        }

        return ids;
    }

    /// <summary>Returns the user, action, result and detail of each entry about the job, oldest first.</summary>
    protected async Task<string[]> ReadAuditAsync(long id) =>
        (await Fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "Username", "Action", "Result", "Detail")
            FROM "AuditEntries" WHERE "BulkReplayId" = {id} ORDER BY "Id"
            """)).Split('\n');
}
