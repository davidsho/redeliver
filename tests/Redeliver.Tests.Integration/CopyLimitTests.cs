using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>The limits of a copy, and the streams that aren't copied.</summary>
public sealed class CopyLimitTests : CopyTest
{
    [Fact]
    public async Task A_copy_keeps_messages_for_24_hours_and_drops_the_oldest_when_it_reaches_1024_MB()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);

        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();

        await AssertLimitsAsync(TimeSpan.FromHours(24), 1024);
    }

    [Fact]
    public async Task Changed_limits_apply_to_a_copy_that_exists_and_keep_what_it_holds()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        await TerminateAsync(1);
        await StopAppAsync();

        await StartAppWithCopiesAsync(hours: "2", megabytes: "5");
        await WaitUntilCopyingAsync();

        await AssertLimitsAsync(TimeSpan.FromHours(2), 5);
        (await ReadInfoAsync(Copy)).State.Messages.ShouldBe(1);
    }

    /// <summary>Handled messages that the copy still needs would fill it, so it would refuse or lose others.</summary>
    [Theory]
    [InlineData("messages", StreamConfigDiscard.New)]
    [InlineData("messages", StreamConfigDiscard.Old)]
    [InlineData("bytes", StreamConfigDiscard.New)]
    [InlineData("bytes", StreamConfigDiscard.Old)]
    [InlineData("messages for each subject", StreamConfigDiscard.Old)]
    public async Task A_stream_that_can_be_full_is_not_copied(string limit, StreamConfigDiscard discard)
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue, orders => AddLimit(orders, limit, discard));

        await StartAppWithCopiesAsync();

        var copy = (await WaitForCopiesAsync(copies => copies[0].Problem is not null)).ShouldHaveSingleItem();
        copy.Problem.ShouldNotBeNull().ShouldContain("limit");
        copy.Progress.ShouldBeNull();
        (await ExistsAsync(Copy)).ShouldBeFalse();
        (await ListConsumersAsync()).ShouldBe(["billing"]);
    }

    [Fact]
    public async Task A_copy_is_deleted_when_its_stream_is_given_a_limit()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();

        await Services.JetStream.UpdateStreamAsync(
            new StreamConfig("ORDERS", ["ORDERS.>"]) { Retention = StreamConfigRetention.Workqueue, MaxMsgs = 200 },
            Cancellation);

        await WaitUntilGoneAsync(Copy);
        (await ReadCopiesAsync())[0].Problem.ShouldNotBeNull().ShouldContain("limit");
    }

    [Fact]
    public async Task Streams_that_do_not_need_or_allow_a_copy_are_named_and_the_others_are_still_copied()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await Services.CreateStreamAsync("EVENTS");

        await StartAppWithCopiesAsync($"EVENTS, NOWHERE,not.a.name,{OwnStream}, ORDERS,");

        var copies = await WaitForCopiesAsync(copies => copies[^1].Progress is not null);
        copies.Select(copy => copy.Stream).ShouldBe(["EVENTS", "NOWHERE", "not.a.name", OwnStream, "ORDERS"]);
        copies[0].Problem.ShouldNotBeNull().ShouldContain("keeps");
        copies[1].Problem.ShouldNotBeNull().ShouldContain("no stream NOWHERE");
        copies[2].Problem.ShouldNotBeNull().ShouldContain("no stream not.a.name");
        copies[3].Problem.ShouldNotBeNull().ShouldContain("Redeliver's own");
        copies[4].Problem.ShouldBeNull();
        App!.Log.Count(entry => entry.Message.Contains("no stream NOWHERE", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public async Task A_stream_that_is_created_later_is_copied_from_then_on()
    {
        await StartAppWithCopiesAsync();
        await WaitForCopiesAsync(copies => copies[0].Problem is not null);

        await CreateOrdersAsync(StreamConfigRetention.Workqueue);

        await WaitUntilCopyingAsync();
    }

    private static void AddLimit(StreamConfig stream, string limit, StreamConfigDiscard discard)
    {
        stream.Discard = discard;
        switch (limit)
        {
            case "messages":
                stream.MaxMsgs = 200;
                break;
            case "bytes":
                stream.MaxBytes = 10_000;
                break;
            default:
                stream.MaxMsgsPerSubject = 200;
                break;
        }
    }

    private async Task AssertLimitsAsync(TimeSpan age, long megabytes)
    {
        var config = (await ReadInfoAsync(Copy)).Config;
        config.MaxAge.ShouldBe(age);
        config.MaxBytes.ShouldBe(megabytes * 1024 * 1024);
        config.Discard.ShouldBe(StreamConfigDiscard.Old);
    }
}
