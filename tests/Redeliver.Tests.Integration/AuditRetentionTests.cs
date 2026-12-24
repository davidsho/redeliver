using System.Diagnostics;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>How long audit entries are kept, whatever happens to the failures they are about.</summary>
public sealed class AuditRetentionTests : FailureCaptureTest
{
    [Fact]
    public async Task Entries_disappear_after_a_year_and_outlive_their_failure()
    {
        await StartAppAsync();
        await InsertAsync(failureId: 1, "365 days");
        await InsertAsync(failureId: 2, "364 days 23 hours");

        // Hidden at once, before it is deleted.
        await AssertListsFailuresAsync(2);
        await RestartAppAsync(retentionDays: "1");

        await AssertStoredBecomesAsync("2");
        await AssertListsFailuresAsync(2);
    }

    [Fact]
    public async Task The_time_that_entries_are_kept_can_be_changed_without_changing_that_of_failures()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(1);
        await AssertListsSequencesAsync(1);
        await MakeOlderAsync(sequence: 1, "3 days");
        await InsertAsync(failureId: 1, "3 days");
        await InsertAsync(failureId: 2, "1 day");

        await RestartAppAsync(auditRetentionDays: "2");

        await AssertStoredBecomesAsync("2");
        await AssertListsFailuresAsync(2);
        await AssertListsSequencesAsync(1);
    }

    private async Task InsertAsync(long failureId, string age) =>
        await Postgres.QueryAsync(
            $"""
            INSERT INTO "AuditEntries" ("At", "Action", "Username", "NormalisedUsername", "FailureId", "Result")
            VALUES (now() - interval '{age}', 'Replay', 'admin', 'ADMIN', {failureId}, 'Succeeded')
            """);

    private async Task AssertListsFailuresAsync(params long?[] ids) =>
        (await new AuditLog(Browser!).ReadAsync("?action=replay")).Entries
            .Select(entry => entry.FailureId).ShouldBe(ids);

    /// <summary>Old entries are deleted soon after the app starts.</summary>
    private async Task AssertStoredBecomesAsync(string expected)
    {
        var waited = Stopwatch.StartNew();
        var stored = await ReadStoredAsync();
        while (stored != expected && waited.Elapsed < FailureList.TimeToRecover)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
            stored = await ReadStoredAsync();
        }

        stored.ShouldBe(expected);
    }

    private Task<string> ReadStoredAsync() =>
        Postgres.QueryAsync("""SELECT "FailureId" FROM "AuditEntries" WHERE "Action" = 'Replay' ORDER BY 1""");
}
