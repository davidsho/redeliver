using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class CaptureLogTests : FailureCaptureTest
{
    private const string PostgresCategory = "Redeliver.DatabaseCheck";
    private const string CaptureCategory = "Redeliver.Failures.FailureCapture";

    protected override bool StopsPostgres => true;

    [Fact]
    public async Task Losing_PostgreSQL_while_a_failure_is_saved_is_logged_only_as_that()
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

        await OwnPostgresServer.StopAsync();

        await App!.WaitForLogAsync(PostgresCategory, entry => entry.Exception is not null);
        // Long enough for capture to have failed too, and to have tried again.
        await Task.Delay(TimeSpan.FromSeconds(3), Cancellation);
        App.Log.ShouldNotContain(entry => entry.Category == CaptureCategory);
    }
}
