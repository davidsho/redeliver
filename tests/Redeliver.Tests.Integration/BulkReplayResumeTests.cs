using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Carrying on with a bulk replay that was interrupted. The tests share one app, so each uses a stream of its own, and
/// leaves no job running. What interrupts a job here is that the Operator who started it is disabled.
/// </summary>
public sealed class BulkReplayResumeTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private const string Operator = "olivia";

    private readonly Services _services = new(fixture.App.Nats);
    private readonly Browser _browser = new(fixture.App);
    private readonly Browser _admin = new(fixture.App);

    /// <summary>As the Admin, because the Operator is disabled by then.</summary>
    private BulkReplayJobs Jobs => new(_admin);

    private FailureList List => new(_admin);

    public async ValueTask InitializeAsync()
    {
        await fixture.Postgres.QueryAsync($"""DELETE FROM "Users" WHERE "Username" = '{Operator}'""");
        await fixture.AddUserAsync(Operator, "Operator");
        await SignInAsync(_browser, Operator);
        await SignInAsync(_admin, AppWithAdmin.Admin);
    }

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        _admin.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task Carries_on_at_the_same_rate_with_what_was_not_tried_in_the_name_of_whoever_resumed_it()
    {
        await _services.CreateStreamAsync("RESUMED");
        var refused = await fixture.AddFailureAsync("RESUMED", "$KV.a");
        var failures = await AddAsync("RESUMED", 8);
        var id = await InterruptAsync("RESUMED");
        var before = await Jobs.ReadAsync(id);
        (before.Failed, before.Skipped, before.Sent + before.Remaining).ShouldBe((1, 0, 8));
        var sentBefore = (await _services.ReadAllAsync("RESUMED")).Count;
        sentBefore.ShouldBe(before.Sent);

        await List.DiscardAsync(failures[^1]);
        await fixture.Postgres.QueryAsync($"""DELETE FROM "Failures" WHERE "Id" = {failures[^2]}""");
        (await Jobs.ResumeAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);
        var job = await Jobs.WaitUntilEndedAsync(id);

        (job.State, job.Problem, job.Username, job.ResumedBy, job.Rate, job.Total)
            .ShouldBe(("finished", null, Operator, AppWithAdmin.Admin, 1, 9));
        job.ResumedAt.ShouldNotBeNull().ShouldBeGreaterThan(before.EndedAt!.Value);
        job.EndedAt.ShouldNotBeNull().ShouldBeGreaterThan(job.ResumedAt.Value);
        job.Counts.ShouldBe((6, 1, 2, 0));
        job.Items.Select(item => (item.FailureId, item.Outcome))
            .ShouldBe([(refused, "failed"), (failures[^2], "skipped"), (failures[^1], "skipped")]);
        var stored = await _services.ReadAllAsync("RESUMED");
        stored.Count.ShouldBe(6);
        // How long each takes to arrive differs a little.
        var time = stored[^1].Time - stored[sentBefore].Time;
        time.ShouldBeGreaterThan(TimeSpan.FromSeconds(stored.Count - sentBefore - 1.1));
        (await ReadAuditAsync(id)).ShouldBe(
        [
            $"{Operator}|StartBulkReplay|9 to send, at most 1 a second: open failures with stream RESUMED",
            $"{Operator}|Replay|NATS uses $KV.a itself, so Redeliver sends no messages to it. Nothing was sent.",
            .. Enumerable.Range(1, sentBefore).Select(sequence => $"{Operator}|Replay|Stored in RESUMED at sequence {sequence}"),
            $"admin|ResumeBulkReplay|{before.Remaining} left of 9 to send, at most 1 a second: open failures with stream RESUMED",
            .. Enumerable.Range(sentBefore + 1, 6 - sentBefore)
                .Select(sequence => $"admin|Replay|Stored in RESUMED at sequence {sequence}")
        ]);
    }

    [Fact]
    public async Task Is_refused_while_another_runs_and_two_at_the_same_moment_start_it_once()
    {
        await _services.CreateStreamAsync("TWICE");
        await AddAsync("TWICE", 5);
        var id = await InterruptAsync("TWICE");
        var other = await Jobs.StartAsync("?stream=TWICE", rate: 1);

        var whileOtherRuns = await Jobs.ResumeAsync(id);
        whileOtherRuns.Status.ShouldBe(HttpStatusCode.Conflict);
        whileOtherRuns.Detail.ShouldNotBeNull().ShouldContain($"admin has started bulk replay {other}");
        (await Jobs.ReadAsync(id)).State.ShouldBe("interrupted");
        await Jobs.CancelAsync(other);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Jobs.ResumeAsync(id)));
        await Jobs.CancelAsync(id);

        answers.Count(answer => answer.Status == HttpStatusCode.NoContent).ShouldBe(1);
        answers.Where(answer => answer.Status != HttpStatusCode.NoContent).ShouldAllBe(
            answer => answer.Status == HttpStatusCode.Conflict
                && answer.Detail!.Contains($"admin has resumed bulk replay {id}"));
        (await ReadAuditAsync(id)).Count(entry => entry.Contains("ResumeBulkReplay")).ShouldBe(1);
    }

    [Fact]
    public async Task One_that_was_cancelled_or_has_finished_cannot_be_resumed()
    {
        await _services.CreateStreamAsync("ENDED");
        await AddAsync("ENDED", 4);
        var cancelled = await InterruptAsync("ENDED");
        (await Jobs.CancelAsync(cancelled)).Status.ShouldBe(HttpStatusCode.NoContent);
        var finished = await Jobs.StartAsync("?stream=ENDED");
        await Jobs.WaitUntilEndedAsync(finished);

        foreach (var (id, state) in new[] { (cancelled, "cancelled"), (finished, "finished") })
        {
            var answer = await Jobs.ResumeAsync(id);
            answer.Status.ShouldBe(HttpStatusCode.Conflict);
            answer.Detail.ShouldNotBeNull().ShouldContain("Only an interrupted bulk replay can be resumed");
            (await Jobs.ReadAsync(id)).State.ShouldBe(state);
            (await ReadAuditAsync(id)).ShouldNotContain(entry => entry.Contains("ResumeBulkReplay"));
        }

        (await Jobs.ResumeAsync(finished + 1)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Is_interrupted_again_when_whoever_resumed_it_may_no_longer_replay()
    {
        await _services.CreateStreamAsync("AGAIN");
        await AddAsync("AGAIN", 6);
        var id = await InterruptAsync("AGAIN");
        await SetDisabledAsync(false);
        await SignInAsync(_browser, Operator);
        (await new BulkReplayJobs(_browser).ResumeAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);

        await SetDisabledAsync(true);
        var job = await Jobs.WaitUntilEndedAsync(id);

        (job.State, job.Problem).ShouldBe(("interrupted", $"{Operator}, who resumed it, has been disabled."));
        (await _services.ReadAllAsync("AGAIN")).Count.ShouldBe(job.Sent);
    }

    private static async Task SignInAsync(Browser browser, string username) =>
        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

    /// <summary>Returns the ID of a job that has sent at least one message, and has some left.</summary>
    private async Task<long> InterruptAsync(string stream)
    {
        var id = await new BulkReplayJobs(_browser).StartAsync($"?stream={stream}", rate: 1);
        await Jobs.WaitUntilSentAsync(id, 1);
        await SetDisabledAsync(true);
        (await Jobs.WaitUntilEndedAsync(id)).State.ShouldBe("interrupted");
        return id;
    }

    private async Task SetDisabledAsync(bool isDisabled) =>
        await fixture.Postgres.QueryAsync($"""UPDATE "Users" SET "IsDisabled" = {isDisabled} WHERE "Username" = '{Operator}'""");

    /// <summary>Returns their IDs, oldest first.</summary>
    private async Task<IReadOnlyList<long>> AddAsync(string stream, int count)
    {
        var ids = new List<long>();
        for (var number = 0; number < count; number++)
        {
            ids.Add(await fixture.AddFailureAsync(stream, $"{stream}.a"));
        }

        return ids;
    }

    private async Task<string[]> ReadAuditAsync(long id) =>
        (await fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "Username", "Action", "Detail")
            FROM "AuditEntries" WHERE "BulkReplayId" = {id} ORDER BY "Id"
            """)).Split('\n');
}
