using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What happens to failures when the app or NATS stops and returns.</summary>
public sealed class FailureRecoveryTests : FailureCaptureTest
{
    [Fact]
    public async Task Failures_announced_while_the_app_is_stopped_appear_once_each_when_it_returns()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(1);
        await List.WaitForCountAsync(1, FailureList.TimeToAppear);
        await StopAppAsync();

        await TerminateAsync(3);
        await StartAppAsync();

        await AssertListsSequencesAsync(1, 2, 3, 4);
    }

    [Fact]
    public async Task Failures_from_before_the_first_start_do_not_appear()
    {
        await CreateOrdersAsync();
        await TerminateAsync(1);

        await StartAppAsync();
        await TerminateAsync(1);

        await AssertListsSequencesAsync(2);
    }

    [Fact]
    public async Task An_app_that_stops_partway_through_capturing_loses_and_duplicates_nothing()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await Postgres.QueryAsync(
            """
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE INSERT ON "Failures" FOR EACH ROW WHEN (NEW."Sequence" = 2) EXECUTE FUNCTION fail();
            """);
        await TerminateAsync(3);
        // It has taken all three, saved the first, and can't save the second.
        (await List.WaitForCaptureStateAsync("notRunning")).Capture.State.ShouldBe("notRunning");
        await StopAppAsync();

        await Postgres.QueryAsync("""DROP TRIGGER fail ON "Failures" """);
        await StartAppAsync();

        await AssertListsSequencesAsync(1, 2, 3);
    }

    [Fact]
    public async Task Failures_still_appear_after_NATS_restarts()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await Nats.RestartAsync(NatsServer.WithJetStream + " --store_dir /tmp/kept");
        await CreateOrdersAsync();

        await Nats.RestartAsync(NatsServer.WithJetStream + " --store_dir /tmp/kept");
        (await List.WaitForCaptureStateAsync("running")).Capture.State.ShouldBe("running");
        await TerminateAsync(1);

        await AssertListsSequencesAsync(1);
    }
}
