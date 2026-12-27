using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Carrying on with a bulk replay that was interrupted. What interrupts a job here is that the Operator who started it
/// is disabled.
/// </summary>
public sealed class BulkReplayResumeTests(AppWithAdmin fixture) : BulkReplayTest(fixture)
{
    /// <summary>As the Admin, because the Operator is disabled by then.</summary>
    private BulkReplayJobs Jobs => new(Admin);

    private FailureList List => new(Admin);

    [Fact]
    public async Task Carries_on_at_the_same_rate_with_what_was_not_tried_in_the_name_of_whoever_resumed_it()
    {
        await Services.CreateStreamAsync("RESUMED");
        var refused = await Fixture.AddFailureAsync("RESUMED", "$KV.a");
        var failures = await AddAsync("RESUMED", 8);
        var id = await InterruptAsync("RESUMED");
        var before = await Jobs.ReadAsync(id);
        (before.Failed, before.Skipped, before.Sent + before.Remaining).ShouldBe((1, 0, 8));
        var sentBefore = (await Services.ReadAllAsync("RESUMED")).Count;
        sentBefore.ShouldBe(before.Sent);

        await List.DiscardAsync(failures[^1]);
        await Fixture.Postgres.QueryAsync($"""DELETE FROM "Failures" WHERE "Id" = {failures[^2]}""");
        (await Jobs.ResumeAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);
        var job = await Jobs.WaitUntilEndedAsync(id);

        (job.State, job.Problem, job.Username, job.ResumedBy, job.Rate, job.Total)
            .ShouldBe(("finished", null, Operator, AppWithAdmin.Admin, 1, 9));
        job.ResumedAt.ShouldNotBeNull().ShouldBeGreaterThan(before.EndedAt!.Value);
        job.EndedAt.ShouldNotBeNull().ShouldBeGreaterThan(job.ResumedAt.Value);
        job.Counts.ShouldBe((6, 1, 2, 0));
        job.Items.Select(item => (item.FailureId, item.Outcome))
            .ShouldBe([(refused, "failed"), (failures[^2], "skipped"), (failures[^1], "skipped")]);
        var stored = await Services.ReadAllAsync("RESUMED");
        stored.Count.ShouldBe(6);
        // How long each takes to arrive differs a little.
        var time = stored[^1].Time - stored[sentBefore].Time;
        time.ShouldBeGreaterThan(TimeSpan.FromSeconds(stored.Count - sentBefore - 1.1));
        var entries = await ReadAuditAsync(id);
        entries.Select(entry => string.Join('|', entry.Split('|').Take(3))).ShouldBe(
        [
            $"{Operator}|StartBulkReplay|Succeeded",
            $"{Operator}|Replay|Refused",
            .. Enumerable.Repeat($"{Operator}|Replay|Succeeded", sentBefore),
            "admin|ResumeBulkReplay|Succeeded",
            .. Enumerable.Repeat("admin|Replay|Succeeded", 6 - sentBefore)
        ]);
        entries.Single(entry => entry.Contains("ResumeBulkReplay")).ShouldEndWith(
            $"|{before.Remaining} left of 9 to send, at most 1 a second: open failures with stream RESUMED");
    }

    [Fact]
    public async Task Is_refused_while_another_runs_and_two_at_the_same_moment_start_it_once()
    {
        await Services.CreateStreamAsync("TWICE");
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
        await Services.CreateStreamAsync("ENDED");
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
        await Services.CreateStreamAsync("AGAIN");
        await AddAsync("AGAIN", 6);
        var id = await InterruptAsync("AGAIN");
        await SetDisabledAsync(false);
        await SignInAsync(Browser, Operator);
        (await new BulkReplayJobs(Browser).ResumeAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);

        await SetDisabledAsync(true);
        var job = await Jobs.WaitUntilEndedAsync(id);

        (job.State, job.Problem).ShouldBe(("interrupted", $"{Operator}, who resumed it, has been disabled."));
        (await Services.ReadAllAsync("AGAIN")).Count.ShouldBe(job.Sent);
    }

    /// <summary>Returns the ID of a job that has sent at least one message, and has some left.</summary>
    private async Task<long> InterruptAsync(string stream)
    {
        var id = await new BulkReplayJobs(Browser).StartAsync($"?stream={stream}", rate: 1);
        await Jobs.WaitUntilSentAsync(id, 1);
        await SetDisabledAsync(true);
        (await Jobs.WaitUntilEndedAsync(id)).State.ShouldBe("interrupted");
        return id;
    }

    private async Task SetDisabledAsync(bool isDisabled) =>
        await Fixture.Postgres.QueryAsync($"""UPDATE "Users" SET "IsDisabled" = {isDisabled} WHERE "Username" = '{Operator}'""");
}
