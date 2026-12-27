using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>How long Redeliver waits before it deletes a copy that its stream may still need.</summary>
public sealed class CopyRemovalTimeTests : CopyTest
{
    private const string UpkeepCategory = "Redeliver.Copies.CopyUpkeep";

    protected override bool StopsPostgres => true;

    [Fact]
    public async Task A_copy_that_holds_messages_is_deleted_after_a_minute_and_the_page_says_what_is_left()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        await PauseCopyingAsync();
        await TerminateAsync(3);
        await StopAppAsync();

        await StartAppAsync();
        (await WaitForCopiesAsync(copies => copies.Count == 1)).ShouldHaveSingleItem()
            .Problem.ShouldNotBeNull().ShouldContain("removing");
        await List.WaitForCountAsync(3, FailureList.TimeToRecover);
        (await ExistsAsync(Copy)).ShouldBeTrue();

        await PassMinutesUntilGoneAsync(App!);
        var left = (await WaitForCopiesAsync(copies => copies is [{ Problem: { } problem }] && problem.Contains("up to 3 messages")))[0];
        left.Stream.ShouldBe("ORDERS");
        left.Problem.ShouldNotBeNull().ShouldContain("NATS restarts");
        (await ReadInfoAsync("ORDERS")).State.Messages.ShouldBe(3);
    }

    [Fact]
    public async Task The_minute_starts_only_once_the_failures_that_need_the_copy_are_saved()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        await PauseCopyingAsync();
        // Before the message fails, so that only the next app can save the failure.
        await StopAppAsync();
        await TerminateAsync(1);
        await OwnPostgresServer.StopAsync();

        await using var app = new RedeliverApp(Nats, postgres: Postgres.ConnectionString);
        using var client = app.CreateClient();
        await WaitUntilRemovingAsync(app);
        app.Clock.Advance(TimeSpan.FromHours(1));
        await OwnPostgresServer.StartAsync();
        await AssertStoredCountBecomesAsync("1");

        // Long enough for two more checks.
        await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
        (await ExistsAsync(Copy)).ShouldBeTrue("the stream still holds a message for it");
        await PassMinutesUntilGoneAsync(app);
        await app.WaitForLogAsync(
            UpkeepCategory, entry => entry.Message.Contains("up to 1 message that was", StringComparison.Ordinal));
    }

    /// <summary>As when an update starts the new Redeliver before it stops the old one.</summary>
    [Fact]
    public async Task A_copy_made_by_another_Redeliver_that_is_still_running_is_deleted_within_a_minute()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppAsync();
        var updated = App!;
        // Long enough for it to find no copies, twice.
        await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
        await using (var old = new RedeliverApp(
            Nats, postgres: Postgres.ConnectionString, copies: new CopyVariables("ORDERS")))
        {
            using var client = old.CreateClient();
            await WaitUntilExistsAsync(Copy);
            await old.StopAsync();

            updated.Clock.Advance(TimeSpan.FromMinutes(1));

            await WaitUntilGoneAsync(Copy);
        }
    }

    [Fact]
    public async Task A_copy_is_never_deleted_before_the_failures_that_need_it_are_saved()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        await StopAppAsync();
        await TerminateAsync(1);
        await OwnPostgresServer.StopAsync();

        await using var app = new RedeliverApp(Nats, postgres: Postgres.ConnectionString);
        using var client = app.CreateClient();
        await WaitUntilRemovingAsync(app);
        app.Clock.Advance(TimeSpan.FromHours(1));
        // Long enough for two more checks.
        await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
        (await ExistsAsync(Copy)).ShouldBeTrue();
        await OwnPostgresServer.StartAsync();

        await WaitUntilGoneAsync(Copy);
        (await Postgres.QueryAsync("""SELECT count(*) FROM "Failures" WHERE "Subject" = 'ORDERS.created'""")).ShouldBe("1");
    }

    private static Task WaitUntilRemovingAsync(RedeliverApp app) =>
        app.WaitForLogAsync(UpkeepCategory, entry => entry.Message.Contains("removing", StringComparison.Ordinal));

    /// <summary>More than one, because the app may start its minute after the first has passed.</summary>
    private async Task PassMinutesUntilGoneAsync(RedeliverApp app)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        while (await ExistsAsync(Copy))
        {
            app.Clock.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token);
        }
    }
}
