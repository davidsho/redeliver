using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>How long failures are kept.</summary>
public sealed class FailureRetentionTests : FailureCaptureTest
{
    [Fact]
    public async Task Failures_disappear_after_30_days()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(2);
        await AssertListsSequencesAsync(1, 2);

        await MakeOlderAsync(sequence: 1, "30 days");
        await MakeOlderAsync(sequence: 2, "29 days 23 hours");
        await AssertListsSequencesAsync(2);
        await RestartAppAsync();

        // Deleted too, soon after the app starts.
        await AssertStoredCountBecomesAsync("1");
        await AssertListsSequencesAsync(2);
    }

    [Fact]
    public async Task The_time_that_failures_are_kept_can_be_changed()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(1);
        await AssertListsSequencesAsync(1);
        await MakeOlderAsync(sequence: 1, "3 days");

        await RestartAppAsync(retentionDays: "4");
        await AssertListsSequencesAsync(1);
        await RestartAppAsync(retentionDays: "2");

        (await List.ReadAsync()).Failures.ShouldBeEmpty();
        await AssertStoredCountBecomesAsync("0");
        (await Services.JetStream.GetStreamAsync(OwnStream, cancellationToken: Cancellation))
            .Info.Config.MaxAge.ShouldBe(TimeSpan.FromDays(2));
    }
}
