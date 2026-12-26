using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>When Redeliver deletes a copy, and what it does first so that nothing is lost.</summary>
public sealed class CopyRemovalTests : CopyTest
{
    private const string UpkeepCategory = "Redeliver.Copies.CopyUpkeep";

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_stream_that_is_no_longer_configured_loses_its_copy_and_the_extra_consumer(
        StreamConfigRetention retention)
    {
        await CreateOrdersAsync(retention);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        await StopAppAsync();
        await TerminateAsync(1);

        await StartAppAsync();

        await WaitUntilGoneAsync(Copy);
        (await ListConsumersAsync()).ShouldBe(["billing"]);
        (await List.ReadAsync()).Failures.ShouldHaveSingleItem()
            .IsMessageAvailable.ShouldBeTrue("the failure should be saved before its copy is deleted");
        (await WaitForCopiesAsync(copies => copies.Count == 0)).ShouldBeEmpty();
    }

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
        await TerminateAsync(1);
        await StopAppAsync();
        await Postgres.StopAsync();

        await using var app = new RedeliverApp(Nats, postgres: Postgres.ConnectionString);
        using var client = app.CreateClient();
        await WaitUntilRemovingAsync(app);
        app.Clock.Advance(TimeSpan.FromHours(1));
        await Postgres.StartAsync();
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
        await Postgres.StopAsync();

        await using var app = new RedeliverApp(Nats, postgres: Postgres.ConnectionString);
        using var client = app.CreateClient();
        await WaitUntilRemovingAsync(app);
        app.Clock.Advance(TimeSpan.FromHours(1));
        // Long enough for two more checks.
        await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
        (await ExistsAsync(Copy)).ShouldBeTrue();
        await Postgres.StartAsync();

        await WaitUntilGoneAsync(Copy);
        (await Postgres.QueryAsync("""SELECT count(*) FROM "Failures" WHERE "Subject" = 'ORDERS.created'""")).ShouldBe("1");
    }

    [Fact]
    public async Task A_stream_that_only_has_the_name_of_a_copy_is_never_changed_or_deleted()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await Services.JetStream.CreateStreamAsync(new StreamConfig(Copy, ["theirs.>"]), Cancellation);

        await StartAppWithCopiesAsync();
        (await WaitForCopiesAsync(copies => copies[0].Problem is not null))[0].Problem.ShouldNotBeNull().ShouldContain(Copy);
        await StopAppAsync();
        await StartAppAsync();
        await TerminateAsync(1);
        await AssertListsSequencesAsync(1);

        (await ReadInfoAsync(Copy)).Config.Subjects.ShouldBe(["theirs.>"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failure_never_shows_a_copied_message_from_before_or_after_its_stream_was_created_again(
        bool failsInNewStream)
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        await StopAppAsync();
        await Services.PublishAsync("ORDERS.old", "old"u8.ToArray());
        await Services.TerminateNextAsync("ORDERS", "billing");
        await WaitUntilEmptyAsync();
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        if (failsInNewStream)
        {
            // Has the same sequence as the old one.
            await Services.PublishAsync("ORDERS.new", "new"u8.ToArray());
            await Services.TerminateNextAsync("ORDERS", "billing");
        }

        await StartAppWithCopiesAsync();

        var failures = await List.WaitForCountAsync(failsInNewStream ? 2 : 1, FailureList.TimeToRecover);
        failures.OrderBy(failure => failure.AnnouncedAt).Select(failure => failure.Subject)
            .ShouldBe(failsInNewStream ? ["ORDERS.old", null] : ["ORDERS.old"]);
        // The copy starts again, so that the new stream's failures can be read from now on.
        await WaitUntilCopyOfCurrentStreamAsync();
        await WaitUntilCopyingAsync();
        await TerminateAsync(1);
        await List.WaitForAsync(
            answer => answer.Failures.Any(failure => failure.Subject == "ORDERS.created"), FailureList.TimeToRecover);
        (await List.ReadAsync()).Failures.ShouldContain(failure => failure.Subject == "ORDERS.created");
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

    private async Task WaitUntilCopyOfCurrentStreamAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        var created = (await ReadInfoAsync("ORDERS")).Created;
        while (!await ExistsAsync(Copy) || (await ReadInfoAsync(Copy)).Created < created)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }
}
