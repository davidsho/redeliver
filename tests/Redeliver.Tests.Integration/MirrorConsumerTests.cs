using System.Diagnostics;

using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What a mirror means for the user's own consumers, and what deleting it leaves behind.</summary>
public sealed class MirrorConsumerTests : MirrorTest
{
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task Consumers_can_be_added_changed_and_deleted_beside_a_mirror(StreamConfigRetention retention)
    {
        await CreateStreamAsync(retention);
        // A work queue allows only one consumer for each subject.
        await Services.AddConsumerAsync(Stream, App, filters: "ORDERS.created");
        await StartMirrorAsync();

        await Services.AddConsumerAsync(Stream, "refunds", filters: "ORDERS.refunded");
        await Services.PublishAsync("ORDERS.refunded", [1]);
        await Services.TerminateNextAsync(Stream, "refunds");
        await Services.AddConsumerAsync(Stream, "refunds", deliveries: 3, filters: "ORDERS.returned");
        await Services.PublishAsync("ORDERS.returned", [2]);
        await Services.TerminateNextAsync(Stream, "refunds");
        (await Services.JetStream.GetConsumerAsync(Stream, "refunds", Cancellation)).Info.Config.MaxDeliver.ShouldBe(3);
        await Services.JetStream.DeleteConsumerAsync(Stream, "refunds", Cancellation);
        await HandleAsync(1);

        await WaitUntilCopiedAsync();
        (await Services.ReadAllAsync(Copy)).Select(message => message.Subject)
            .ShouldBe(["ORDERS.refunded", "ORDERS.returned", "ORDERS.created"]);
        await WaitUntilNothingIsHeldAsync();
    }

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_consumer_that_is_created_again_gets_the_messages_a_mirror_holds(
        StreamConfigRetention retention)
    {
        await CreateStreamAsync(retention);
        await HandleAsync(100);
        await CreateAppConsumerAgainAsync();
        (await CountPendingAsync()).ShouldBe(0ul, "without a mirror nothing is delivered twice");
        await StartMirrorAsync();
        await PauseMirrorAsync();
        await HandleAsync(100);

        await CreateAppConsumerAgainAsync();

        (await CountPendingAsync()).ShouldBe(100ul);
    }

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_stream_at_its_consumer_limit_can_be_mirrored_only_from_NATS_2_15(
        StreamConfigRetention retention)
    {
        await CreateStreamAsync(retention, stream => stream.MaxConsumers = 1);
        await CreateMirrorAsync();

        if ((await Nats.ReadVersionAsync()).StartsWith("2.14.", StringComparison.Ordinal))
        {
            await WaitUntilAsync(
                "the mirror reports an error", async () => (await ReadInfoAsync(Copy)).Mirror!.Error is not null);
            (await ReadInfoAsync(Copy)).Mirror!.Error!.Description.ShouldBe("maximum consumers limit reached");
        }
        else
        {
            await HandleAsync(1);
            await WaitUntilCopiedAsync();
        }
    }

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task Deleting_an_idle_mirror_returns_the_stream_to_normal(StreamConfigRetention retention)
    {
        await CreateStreamAsync(retention);
        await StartMirrorAsync();
        await HandleAsync(100);
        await WaitUntilCopiedAsync();
        await WaitUntilNothingIsHeldAsync();

        await Services.DeleteStreamIfAnyAsync(Copy);

        await WaitUntilMirrorConsumerIsGoneAsync();
        await HandleAsync(100);
        (await CountHeldAsync()).ShouldBe(0);
    }

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task Deleting_a_busy_mirror_leaves_handled_messages_only_in_a_work_queue(
        StreamConfigRetention retention)
    {
        await CreateStreamAsync(retention);
        await DeleteMirrorDuringTrafficAsync();

        await WaitUntilMirrorConsumerIsGoneAsync();
        (await CountPendingAsync()).ShouldBe(0ul);
        if (retention == StreamConfigRetention.Interest)
        {
            await WaitUntilNothingIsHeldAsync();
        }
        else
        {
            var left = await CountHeldAsync();
            Report($"left behind: {left}");
            left.ShouldBeInRange(1, MostHeldWhenHealthy * 11 / 10);
            await CreateAppConsumerAgainAsync();
            (await CountPendingAsync()).ShouldBe((ulong)left, "the app gets them a second time");
        }
    }

    [Fact]
    public async Task Restarting_NATS_removes_what_a_deleted_mirror_left_in_a_work_queue()
    {
        await CreateStreamAsync(StreamConfigRetention.Workqueue);
        await DeleteMirrorDuringTrafficAsync();
        (await CountHeldAsync()).ShouldBeGreaterThan(0);

        await Nats.RestartAsync(NatsServer.WithJetStream);

        await WaitUntilNothingIsHeldAsync();
    }

    /// <summary>NATS removes it a moment after it says that the mirror is deleted.</summary>
    private async Task WaitUntilMirrorConsumerIsGoneAsync()
    {
        var waited = Stopwatch.StartNew();
        await WaitUntilAsync("the mirror's consumer is gone", async () => await FindMirrorConsumerAsync() is null);
        Report($"consumer gone after: {waited.ElapsedMilliseconds} ms");
    }

    private async Task CreateAppConsumerAgainAsync()
    {
        await Services.JetStream.DeleteConsumerAsync(Stream, App, Cancellation);
        await Services.AddConsumerAsync(Stream, App);
    }

    /// <summary>Deletes a healthy mirror while the app is publishing and handling messages.</summary>
    private async Task DeleteMirrorDuringTrafficAsync()
    {
        const int count = 500;
        await StartMirrorAsync();
        var terminating = TerminateAsync(count);
        var publishing = PublishAtRateAsync(count, perSecond: 200);
        await WaitUntilAsync("messages are held", async () => await CountHeldAsync() >= 100);

        await Services.DeleteStreamIfAnyAsync(Copy);

        await publishing;
        await terminating;
    }
}
