using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What is left of a bulk replay after the app has stopped.</summary>
public sealed class BulkReplayRestartTests : FailureCaptureTest
{
    private BulkReplayJobs Jobs => new(Browser!);

    [Fact]
    public async Task One_that_was_running_is_interrupted_and_sends_nothing_until_it_is_deleted_like_the_failures()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(4);
        await AssertListsSequencesAsync(1, 2, 3, 4);
        var id = await Jobs.StartAsync("", rate: 1);
        await Jobs.WaitUntilSentAsync(id, 1);
        await StopAppAsync();
        var stored = (await Services.ReadAllAsync("ORDERS")).Count;
        await RecordNextAttemptAsync("Unknown");

        await StartAppAsync();
        var job = await Jobs.WaitUntilEndedAsync(id);
        // Long enough for the next, had it carried on.
        await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);

        job.State.ShouldBe("interrupted");
        job.Problem.ShouldNotBeNull().ShouldContain("stopped");
        job.Counts.ShouldBe((stored - 4, 1, 0, 7 - stored));
        job.Items.ShouldHaveSingleItem().Detail.ShouldNotBeNull().ShouldContain("may or may not have been stored");
        (await Services.ReadAllAsync("ORDERS")).Count.ShouldBe(stored);

        await Postgres.QueryAsync("""UPDATE "BulkReplays" SET "StartedAt" = now() - interval '29 days 23 hours'""");
        await RestartAppAsync();
        await Jobs.WaitUntilEndedAsync(id);
        await RestartAppAsync(retentionDays: "29");
        await AssertDeletedAsync();
    }

    [Fact]
    public async Task A_message_that_was_on_its_way_when_it_was_cancelled_is_still_counted()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(4);
        await AssertListsSequencesAsync(1, 2, 3, 4);
        var id = await Jobs.StartAsync("", rate: 1);
        await Jobs.WaitUntilSentAsync(id, 1);
        (await Jobs.CancelAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);
        await StopAppAsync();
        await RecordNextAttemptAsync("Succeeded");

        await StartAppAsync();
        var job = await Jobs.WaitUntilSentAsync(id, 2);

        job.State.ShouldBe("cancelled");
        job.Counts.ShouldBe((2, 0, 0, 2));
    }

    [Fact]
    public async Task One_that_is_resumed_sends_every_message_once_except_the_one_that_was_on_its_way()
    {
        await StartAppAsync();
        await Services.CreateStreamAsync("ORDERS");
        await AddFailuresAsync(100);
        var id = await Jobs.StartAsync("");
        await Jobs.WaitUntilSentAsync(id, 10);
        await StopAppAsync();
        await RecordNextAttemptAsync("Unknown");

        await StartAppAsync();
        var interrupted = await Jobs.WaitUntilEndedAsync(id);
        interrupted.State.ShouldBe("interrupted");
        interrupted.Remaining.ShouldBeGreaterThan(0);
        (await Jobs.ResumeAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);
        var job = await Jobs.WaitUntilEndedAsync(id);

        (job.State, job.Problem).ShouldBe(("finished", null));
        job.Counts.ShouldBe((99, 1, 0, 0));
        var unknown = job.Items.ShouldHaveSingleItem();
        unknown.Detail.ShouldNotBeNull().ShouldContain("may or may not have been stored");
        // The app stopped before it sent that one, so only resuming could have.
        (await Services.ReadAllAsync("ORDERS")).Select(message => message.Subject).ShouldBe(
            Enumerable.Range(1, 100).Select(number => $"ORDERS.{number}").Where(subject => subject != unknown.Subject));
    }

    private Task<string> AddFailuresAsync(int count) =>
        Postgres.QueryAsync(
            $"""
            INSERT INTO "Failures"
                ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Subject", "Body")
            SELECT gen_random_uuid(), 'Terminated', 'ORDERS', 'billing', number, 1, now(), 'ORDERS.' || number, 'a'
            FROM generate_series(1, {count}) number
            """);

    /// <summary>
    /// As if the app had stopped just after it recorded the next attempt. The one before can still wait for its outcome,
    /// if the app stopped just after it was sent.
    /// </summary>
    private Task<string> RecordNextAttemptAsync(string result) =>
        Postgres.QueryAsync(
            $"""
            INSERT INTO "AuditEntries" ("At", "Action", "Username", "NormalisedUsername", "Result", "BulkReplayId", "FailureId")
            SELECT now(), 'Replay', 'admin', 'ADMIN', '{result}', "BulkReplayId", "FailureId"
            FROM "BulkReplayItems" item
            WHERE "Outcome" = 'Waiting' AND NOT EXISTS (
                SELECT 1 FROM "AuditEntries" entry
                WHERE entry."BulkReplayId" = item."BulkReplayId" AND entry."FailureId" = item."FailureId")
            ORDER BY "Position" LIMIT 1
            """);

    private async Task AssertDeletedAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        while (await Postgres.QueryAsync("""SELECT count(*) FROM "BulkReplays" """) != "0")
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }

        (await Postgres.QueryAsync("""SELECT count(*) FROM "BulkReplayItems" """)).ShouldBe("0");
    }
}
