using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class CaptureLogTests : FailureCaptureTest
{
    private const string NatsCategory = "Redeliver.ConnectionCheck";
    private const string PostgresCategory = "Redeliver.DatabaseCheck";
    private const string CaptureCategory = "Redeliver.Failures.FailureCapture";

    protected override bool StopsPostgres => true;

    [Fact]
    public async Task A_problem_that_only_capture_has_is_logged_once()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await Postgres.QueryAsync(
            """
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE INSERT ON "Failures" FOR EACH ROW EXECUTE FUNCTION fail();
            """);

        await TerminateAsync(1);

        await App!.WaitForLogAsync(CaptureCategory, entry => entry.Exception!.ToString().Contains("The disk is full"));
        // Long enough for it to try again.
        await Task.Delay(TimeSpan.FromSeconds(3), Cancellation);
        App.Log.Count(entry => entry.Category == CaptureCategory).ShouldBe(1);
    }

    [Fact]
    public async Task Losing_PostgreSQL_while_a_failure_is_saved_is_logged_only_as_that()
    {
        await StartAppThatIsSavingAsync();

        await OwnPostgresServer.StopAsync();

        await App!.WaitForLogAsync(PostgresCategory, entry => entry.Exception is not null);
        // Long enough for capture to have failed too, and to have tried again.
        await Task.Delay(TimeSpan.FromSeconds(3), Cancellation);
        App.Log.ShouldNotContain(entry => entry.Category == CaptureCategory);
    }

    /// <summary>It may have failed because of the loss, even if NATS answers again by the time it does.</summary>
    [Fact]
    public async Task A_failure_to_save_during_which_NATS_was_lost_and_returned_is_logged_only_as_the_loss()
    {
        await StartAppThatIsSavingAsync();

        await Nats.StopAsync();
        await App!.WaitForLogAsync(NatsCategory, entry => entry.Exception is not null);
        await Nats.StartAsync(NatsServer.WithJetStream);
        await App.WaitForLogAsync(
            NatsCategory, _ => App.Log.Count(entry => entry.Message == "Connected to NATS") == 2);
        (await Postgres.CancelSleepAsync()).ShouldBe("1", "it should still have been saving");

        // Long enough for capture to have asked NATS again.
        await Task.Delay(TimeSpan.FromSeconds(3), Cancellation);
        App.Log.ShouldNotContain(entry => entry.Category == CaptureCategory);
    }

    /// <summary>Returns while the app waits for PostgreSQL to save a failure.</summary>
    private async Task StartAppThatIsSavingAsync()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await Postgres.QueryAsync(
            """
            CREATE FUNCTION wait() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM pg_sleep(60); RETURN NEW; END $$;
            CREATE TRIGGER wait BEFORE INSERT ON "Failures" FOR EACH ROW EXECUTE FUNCTION wait();
            """);
        await TerminateAsync(1);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        while (!await Postgres.IsSleepingAsync())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }
}
