using System.Net;
using System.Text;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Replaying many failures in one job. The tests share one app, so each uses a stream of its own, and leaves no job
/// running.
/// </summary>
public sealed class BulkReplayTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private const string Operator = "olivia";

    private readonly Services _services = new(fixture.App.Nats);
    private readonly Browser _browser = new(fixture.App);
    private readonly Browser _admin = new(fixture.App);

    private BulkReplayJobs Jobs => new(_browser);

    private FailureList List => new(_browser);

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
    public async Task The_preview_counts_what_can_and_cannot_be_sent_and_names_everyone_who_would_receive_any_of_it()
    {
        await _services.CreateStreamAsync("SEEN");
        await _services.AddConsumerAsync("SEEN", "all");
        await _services.AddConsumerAsync("SEEN", "only-b", filters: "SEEN.b");
        await _services.AddConsumerAsync("SEEN", "only-c", filters: "SEEN.c");
        await _services.CreateStreamAsync("SEEN_TOO");
        foreach (var subject in new[] { "SEEN.a", "SEEN.b", "SEEN.b", "SEEN_TOO.a", "seen.unstored", "$KV.seen.a" })
        {
            await fixture.AddFailureAsync("SEEN", subject);
        }

        await RemoveMessageAsync(await fixture.AddFailureAsync("SEEN", "SEEN.c"));
        await List.DiscardAsync(await fixture.AddFailureAsync("SEEN", "SEEN.c"));
        var lastId = await fixture.AddFailureAsync("ELSEWHERE", "ELSEWHERE.a");

        var preview = await Jobs.PreviewAsync("?stream=SEEN&status=open");

        (preview.Count, preview.Unavailable, preview.WillFail, preview.MaybeStored, preview.LastId).ShouldBe((6, 1, 2, 0, lastId));
        preview.Receivers.Select(receiver => receiver.ToString())
            .ShouldBe(["SEEN: all, only-b", "SEEN_TOO: "], ignoreOrder: true);
    }

    [Fact]
    public async Task Sends_each_message_as_a_single_replay_does_oldest_first_and_no_faster_than_the_rate()
    {
        await _services.CreateStreamAsync("MANY");
        var headers = Encoding.UTF8.GetBytes("NATS/1.0\r\nNats-Msg-Id: 1\r\nTag: one\r\n\r\n");
        var newer = await fixture.AddFailureAsync("MANY", "MANY.newer", age: "1 hour");
        var oldest = await fixture.AddFailureAsync("MANY", "MANY.oldest", age: "3 hours", headers: headers);
        var older = await fixture.AddFailureAsync("MANY", "MANY.older", age: "2 hours");
        var others = await AddAsync("MANY", 5);

        var id = await Jobs.StartAsync("?stream=MANY", rate: 10);
        var job = await Jobs.WaitUntilEndedAsync(id);

        (job.State, job.Problem, job.Username, job.Rate, job.Total).ShouldBe(("finished", null, Operator, 10, 8));
        job.Counts.ShouldBe((8, 0, 0, 0));
        job.Filter.ShouldBe(new ReportedChoice("MANY", null, null, null, null));
        job.EndedAt.ShouldNotBeNull().ShouldBeGreaterThan(job.StartedAt);
        job.Items.ShouldBeEmpty();
        var stored = await _services.ReadAllAsync("MANY");
        stored.Select(message => message.Subject).Take(3).ShouldBe(["MANY.oldest", "MANY.older", "MANY.newer"]);
        stored.Count.ShouldBe(8);
        Encoding.UTF8.GetString(Convert.FromBase64String(stored[0].Hdrs!))
            .ShouldBe("NATS/1.0\r\nOriginal-Nats-Msg-Id: 1\r\nTag: one\r\n\r\n");
        // 8 messages have 7 gaps. How long each takes to arrive differs a little.
        (stored[^1].Time - stored[0].Time).ShouldBeGreaterThan(TimeSpan.FromMilliseconds(650));
        foreach (var failure in new[] { oldest, older, newer }.Concat(others))
        {
            (await List.OpenAsync(failure)).Failure.Status.ShouldBe("replayed");
        }

        (await ReadAuditAsync(id)).ShouldBe(
        [
            $"{Operator}|StartBulkReplay|Succeeded|8 to send, at most 10 a second: open failures with stream MANY",
            .. Enumerable.Range(1, 8).Select(sequence => $"{Operator}|Replay|Succeeded|Stored in MANY at sequence {sequence}")
        ]);
    }

    [Fact]
    public async Task Failures_that_match_later_are_not_sent()
    {
        await _services.CreateStreamAsync("FIXED");
        await AddAsync("FIXED", 2);
        var seen = await Jobs.PreviewAsync("?stream=FIXED");
        var afterLooking = await fixture.AddFailureAsync("FIXED", "FIXED.after-looking", age: "1 day");

        var answer = await Jobs.AskToStartAsync("?stream=FIXED", seen, rate: 5);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        var afterStarting = await fixture.AddFailureAsync("FIXED", "FIXED.after-starting", age: "1 day");
        var job = await Jobs.WaitUntilEndedAsync(long.Parse(answer.Read("id")!, null));

        job.Counts.ShouldBe((2, 0, 0, 0));
        (await List.ReadAsync("?stream=FIXED&status=open")).Failures.Select(failure => failure.Id)
            .ShouldBe([afterLooking, afterStarting], ignoreOrder: true);
    }

    [Fact]
    public async Task Nothing_starts_if_a_failure_that_matches_was_changed_after_the_preview()
    {
        await _services.CreateStreamAsync("SWAPPED");
        var failures = await AddAsync("SWAPPED", 3);
        await List.DiscardAsync(failures[0]);
        var seen = await Jobs.PreviewAsync("?stream=SWAPPED");

        // As many match as before, but not the same ones.
        await List.ReopenAsync(failures[0]);
        await List.DiscardAsync(failures[1]);
        await AssertRefusedAsync("?stream=SWAPPED", seen, 1, HttpStatusCode.PreconditionFailed);

        seen = await Jobs.PreviewAsync("?stream=SWAPPED");
        await List.DiscardAsync(failures[2]);
        var job = await Jobs.WaitUntilEndedAsync(await StartSeenAsync("?stream=SWAPPED", seen));
        job.Counts.ShouldBe((1, 0, 0, 0), "One that no longer matches doesn't prevent the start");
    }

    [Fact]
    public async Task A_failure_that_was_changed_or_has_expired_since_the_start_is_skipped()
    {
        await _services.CreateStreamAsync("CHANGED");
        var failures = await AddAsync("CHANGED", 6);

        var id = await Jobs.StartAsync("?stream=CHANGED", rate: 1);
        await Jobs.WaitUntilSentAsync(id, 1);
        // The next is sent a second after the first, so these are the ones after that.
        (await List.DiscardAsync(failures[2])).Status.ShouldBe(HttpStatusCode.NoContent);
        (await List.ReplayAsync(failures[3])).Status.ShouldBe(HttpStatusCode.OK);
        await List.DiscardAsync(failures[4]);
        (await List.ReopenAsync(failures[4])).Status.ShouldBe(HttpStatusCode.NoContent);
        await fixture.Postgres.QueryAsync(
            $"""UPDATE "Failures" SET "AnnouncedAt" = now() - interval '31 days' WHERE "Id" = {failures[5]}""");
        var job = await Jobs.WaitUntilEndedAsync(id);

        job.State.ShouldBe("finished");
        job.Counts.ShouldBe((2, 0, 4, 0));
        job.Items.Select(item => (item.Position, item.FailureId, item.Outcome, item.IsFailureKept)).ShouldBe(
        [
            (3, failures[2], "skipped", true), (4, failures[3], "skipped", true),
            (5, failures[4], "skipped", true), (6, failures[5], "skipped", false)
        ]);
        job.Items.Take(3).ShouldAllBe(item => item.Detail!.Contains("changed it") && item.Subject == "CHANGED.a");
        job.Items[3].Detail.ShouldNotBeNull().ShouldContain("expired");
        // Two by the job, and one by hand.
        (await _services.ReadAllAsync("CHANGED")).Count.ShouldBe(3);
    }

    [Fact]
    public async Task Only_one_runs_at_a_time_and_any_Operator_can_cancel_it()
    {
        await _services.CreateStreamAsync("LONG");
        await AddAsync("LONG", 5);
        var seen = await Jobs.PreviewAsync("?stream=LONG");
        var id = await Jobs.StartAsync("?stream=LONG", rate: 1);
        await Jobs.WaitUntilSentAsync(id, 1);

        var second = await new BulkReplayJobs(_admin).AskToStartAsync("?stream=LONG", seen, rate: 1);
        second.Status.ShouldBe(HttpStatusCode.Conflict);
        second.Detail.ShouldNotBeNull().ShouldContain(Operator);

        (await new BulkReplayJobs(_admin).CancelAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);
        var sent = (await _services.ReadAllAsync("LONG")).Count;
        // Long enough for the next, had there been one.
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);

        var job = await Jobs.ReadAsync(id);
        job.State.ShouldBe("cancelled");
        job.Counts.ShouldBe(((await _services.ReadAllAsync("LONG")).Count, 0, 0, 5 - job.Sent));
        job.Sent.ShouldBeInRange(sent, sent + 1, "Only one that was already on its way may follow");
        (await ReadAuditAsync(id))[^1].ShouldBe(
            "admin|CancelBulkReplay|Succeeded|5 to send, at most 1 a second: open failures with stream LONG");
        (await Jobs.CancelAsync(id)).Status.ShouldBe(HttpStatusCode.Conflict);
        await Jobs.WaitUntilEndedAsync(await Jobs.StartAsync("?stream=LONG"));
    }

    [Theory]
    [InlineData("DISABLED", """ "IsDisabled" = true """, "disabled")]
    [InlineData("DEMOTED", """ "Role" = 'Viewer' """, "no longer an Operator")]
    public async Task It_stops_when_whoever_started_it_may_no_longer_replay(string stream, string change, string reason)
    {
        await _services.CreateStreamAsync(stream);
        await AddAsync(stream, 5);
        var id = await Jobs.StartAsync($"?stream={stream}", rate: 1);
        await Jobs.WaitUntilSentAsync(id, 1);

        await fixture.Postgres.QueryAsync($"""UPDATE "Users" SET {change} WHERE "Username" = '{Operator}'""");
        var job = await new BulkReplayJobs(_admin).WaitUntilEndedAsync(id);

        job.State.ShouldBe("interrupted");
        job.Problem.ShouldNotBeNull().ShouldContain(reason);
        job.Remaining.ShouldBeGreaterThanOrEqualTo(3);
        (await _services.ReadAllAsync(stream)).Count.ShouldBe(job.Sent);
    }

    [Fact]
    public async Task Every_failure_that_was_not_confirmed_is_listed_with_the_reason_a_page_at_a_time()
    {
        var failures = await AddAsync("$KV", 101);

        var job = await Jobs.WaitUntilEndedAsync(await Jobs.StartAsync("?stream=$KV"));
        var rest = await Jobs.ReadAsync(job.Id, after: 100);

        job.State.ShouldBe("finished");
        job.Counts.ShouldBe((0, 101, 0, 0));
        job.Items.Concat(rest.Items).Select(item => item.FailureId).ShouldBe(failures);
        job.Items.ShouldAllBe(item => item.Outcome == "failed" && item.Detail!.Contains("NATS uses $KV.a itself"));
        (job.HasMore, rest.HasMore).ShouldBe((true, false));
        (await List.OpenAsync(failures[0])).Failure.Status.ShouldBe("open");
    }

    [Fact]
    public async Task More_than_10000_are_refused_with_advice()
    {
        await fixture.Postgres.QueryAsync(
            """
            INSERT INTO "Failures"
                ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Subject", "Body")
            SELECT gen_random_uuid(), 'Terminated', 'HUGE', 'consumer', number, 1, now(), 'HUGE.' || number, 'a'
            FROM generate_series(1, 10000) number
            """);
        await _services.CreateStreamAsync("HUGE");
        var most = await Jobs.PreviewAsync("?stream=HUGE");
        await fixture.AddFailureAsync("HUGE", "HUGE.a");

        var preview = await Jobs.AskPreviewAsync("?stream=HUGE");
        var start = await Jobs.AskToStartAsync("?stream=HUGE", most with { LastId = long.MaxValue }, rate: 1);

        (most.Count, most.WillFail).ShouldBe((10_000, 0));
        most.Receivers.ShouldHaveSingleItem().Stream.ShouldBe("HUGE");
        foreach (var answer in new[] { preview, start })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.Detail.ShouldNotBeNull().ShouldContain("Narrow the filter");
        }

        var id = await StartSeenAsync("?stream=HUGE", most);
        (await Jobs.ReadAsync(id)).Total.ShouldBe(10_000);
        (await Jobs.CancelAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task What_cannot_be_started_is_refused_and_nothing_is_sent()
    {
        await _services.CreateStreamAsync("REFUSED");
        await RemoveMessageAsync(await fixture.AddFailureAsync("REFUSED", "REFUSED.gone"));
        var none = await Jobs.PreviewAsync("?stream=REFUSED");
        (none.Count, none.Unavailable).ShouldBe((0, 1));
        await AssertRefusedAsync("?stream=REFUSED", none, 1, HttpStatusCode.UnprocessableEntity);

        var id = await fixture.AddFailureAsync("REFUSED", "REFUSED.a");
        await List.DiscardAsync(id);
        var seen = (await Jobs.PreviewAsync("?stream=REFUSED")) with { LastId = long.MaxValue };
        await AssertRefusedAsync("?stream=REFUSED&status=discarded", seen, 1, HttpStatusCode.BadRequest);
        await List.ReopenAsync(id);
        await AssertRefusedAsync("?stream=REFUSED", seen, 1, HttpStatusCode.PreconditionFailed);
        seen = await Jobs.PreviewAsync("?stream=REFUSED");
        await AssertRefusedAsync("?stream=REFUSED", seen, 0, HttpStatusCode.BadRequest);
        await AssertRefusedAsync("?stream=REFUSED", seen, 51, HttpStatusCode.BadRequest);

        (await _services.ReadAllAsync("REFUSED")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_Viewer_sees_a_job_but_cannot_start_or_cancel_one()
    {
        await _services.CreateStreamAsync("WATCHED");
        await AddAsync("WATCHED", 1);
        await fixture.AddUserAsync("viewer", "Viewer");
        using var viewer = new Browser(fixture.App);
        await SignInAsync(viewer, "viewer");
        var watched = new BulkReplayJobs(viewer);
        var seen = await Jobs.PreviewAsync("?stream=WATCHED");

        (await watched.AskToStartAsync("?stream=WATCHED", seen, rate: 1)).Status.ShouldBe(HttpStatusCode.Forbidden);
        var id = await StartSeenAsync("?stream=WATCHED", seen);
        (await watched.CancelAsync(id)).Status.ShouldBe(HttpStatusCode.Forbidden);

        (await watched.WaitUntilEndedAsync(id)).Counts.ShouldBe((1, 0, 0, 0));
        var listed = (await watched.ListAsync()).BulkReplays[0];
        (listed.Id, listed.Username, listed.State, listed.Total).ShouldBe((id, Operator, "finished", 1));
        (await watched.AskAsync(id + 1)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_list_shows_the_newest_100_and_then_older_ones()
    {
        await fixture.Postgres.QueryAsync(
            """
            INSERT INTO "BulkReplays" ("Username", "StartedAt", "EndedAt", "Rate", "State", "Total")
            SELECT 'olivia', now(), now(), 1, 'Finished', 1 FROM generate_series(1, 101)
            """);

        var newest = await Jobs.ListAsync();
        var older = await Jobs.ListAsync($"?before={newest.BulkReplays[^1].Id}");

        (newest.BulkReplays.Count, newest.HasOlder, older.HasOlder).ShouldBe((100, true, false));
        newest.BulkReplays.Concat(older.BulkReplays).Select(job => job.Id).ShouldBeInOrder(SortDirection.Descending);
        older.BulkReplays[0].Id.ShouldBe(newest.BulkReplays[^1].Id - 1);
    }

    [Fact]
    public async Task The_audit_log_links_what_it_records_to_the_job()
    {
        await _services.CreateStreamAsync("AUDITED");
        await AddAsync("AUDITED", 1);
        var id = await Jobs.StartAsync("?stream=AUDITED&subject=AUDITED.*&from=2026-01-02T03:04:05Z");
        await Jobs.WaitUntilEndedAsync(id);

        var entries = (await new AuditLog(_admin).ReadAsync($"?username={Operator}")).Entries;

        entries.Where(entry => entry.BulkReplayId == id)
            .Select(entry => (entry.Action, entry.IsBulkReplayKept, entry.Detail)).ShouldBe(
            [
                ("replay", true, "Stored in AUDITED at sequence 1"),
                ("startBulkReplay", true, "1 to send, at most 50 a second: open failures with stream AUDITED, "
                    + "subject AUDITED.*, from 2026-01-02 03:04:05 UTC")
            ]);
    }

    private static async Task SignInAsync(Browser browser, string username) =>
        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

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

    private async Task RemoveMessageAsync(long id) =>
        await fixture.Postgres.QueryAsync($"""UPDATE "Failures" SET "Subject" = NULL, "Body" = NULL WHERE "Id" = {id}""");

    private async Task<long> StartSeenAsync(string filter, ReportedPreview seen)
    {
        var answer = await Jobs.AskToStartAsync(filter, seen, rate: 1);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return long.Parse(answer.Read("id")!, null);
    }

    private async Task AssertRefusedAsync(string filter, ReportedPreview seen, int rate, HttpStatusCode status)
    {
        var answer = await Jobs.AskToStartAsync(filter, seen, rate);
        answer.Status.ShouldBe(status, answer.Body);
        answer.Detail.ShouldNotBeNullOrEmpty();
    }

    private async Task<string[]> ReadAuditAsync(long id) =>
        (await fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "Username", "Action", "Result", "Detail")
            FROM "AuditEntries" WHERE "BulkReplayId" = {id} ORDER BY "Id"
            """)).Split('\n');
}
