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
        // As if it had stopped just after it recorded the next attempt.
        await Postgres.QueryAsync(
            """
            INSERT INTO "AuditEntries" ("At", "Action", "Username", "NormalisedUsername", "Result", "BulkReplayId", "FailureId")
            SELECT now(), 'Replay', 'admin', 'ADMIN', 'Unknown', "BulkReplayId", "FailureId"
            FROM "BulkReplayItems" WHERE "Outcome" = 'Waiting' ORDER BY "Position" LIMIT 1
            """);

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
