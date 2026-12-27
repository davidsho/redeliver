using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What happens when the copy, the user's stream or the storage is full.</summary>
public sealed class MirrorFullTests : MirrorTest
{
    private const int StreamIsFull = 10077;
    private const int StorageIsFull = 10023;

    /// <summary>NATS stores 45 bytes for each message here.</summary>
    private const int BytesForOne = 60;

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_full_copy_that_drops_its_oldest_messages_holds_nothing(StreamConfigRetention retention)
    {
        await CreateStreamAsync(retention);
        await StartMirrorAsync(copy => copy.MaxMsgs = 100);

        await HandleAsync(2000);

        await WaitUntilCopiedAsync();
        await WaitUntilNothingIsHeldAsync();
        (await ReadInfoAsync(Copy)).State.FirstSeq.ShouldBe(1901ul);
    }

    /// <summary>NATS may count up to one batch as copied although the copy was already full.</summary>
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_full_copy_that_refuses_new_messages_holds_all_the_later_ones(StreamConfigRetention retention)
    {
        const int count = 3000;
        await CreateStreamAsync(retention);
        await StartMirrorAsync(copy =>
        {
            copy.MaxMsgs = 100;
            copy.Discard = StreamConfigDiscard.New;
        });

        await HandleAsync(count);

        // Longer than a healthy mirror takes to release what it holds.
        await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
        var held = await CountHeldAsync();
        var copied = (await ReadInfoAsync(Copy)).State.Messages;
        Report($"held: {held}, copied: {copied}, neither: {Math.Max(0, count - held - copied)}");
        copied.ShouldBe(100);
        held.ShouldBeGreaterThanOrEqualTo(count - MostHeldWhenHealthy);
    }

    /// <summary>
    /// A mirror releases messages after a second without a new one, or after many messages, not after each one. There
    /// is room for only one message, so that a slow machine is very unlikely to hide this: two messages within a second
    /// are enough.
    /// </summary>
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue, 1, -1)]
    [InlineData(StreamConfigRetention.Workqueue, -1, BytesForOne)]
    [InlineData(StreamConfigRetention.Interest, 1, -1)]
    [InlineData(StreamConfigRetention.Interest, -1, BytesForOne)]
    public async Task Steady_traffic_fills_a_small_stream_that_refuses_new_messages_even_if_the_mirror_is_healthy(
        StreamConfigRetention retention, long mostMessages, long mostBytes)
    {
        const int moreThanFits = 400;
        await CreateStreamAsync(retention, stream =>
        {
            stream.MaxMsgs = mostMessages;
            stream.MaxBytes = mostBytes;
            stream.Discard = StreamConfigDiscard.New;
        });
        (await HandleUntilRefusedAsync(moreThanFits)).ShouldBeNull("without a mirror the stream never fills");
        await StartMirrorAsync();

        (await HandleUntilRefusedAsync(moreThanFits)).ShouldBe(StreamIsFull);

        await WaitUntilCopiedAsync();
        await WaitUntilNothingIsHeldAsync();
        await HandleAsync(1);
    }

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_copy_without_a_size_limit_can_use_up_the_storage_the_users_stream_needs(
        StreamConfigRetention retention)
    {
        await Nats.RestartWithConfigAsync("jetstream { store_dir: /tmp/small, max_file_store: 3MB }");
        var body = new byte[1000];
        const int moreThanFits = 4000;
        await CreateStreamAsync(retention);
        await StartMirrorAsync(copy => copy.MaxBytes = 1_000_000);
        (await HandleUntilRefusedAsync(moreThanFits, body)).ShouldBeNull("the copy drops its oldest messages");

        await Services.DeleteStreamIfAnyAsync(Copy);
        await CreateStreamAsync(retention);
        await StartMirrorAsync();

        (await HandleUntilRefusedAsync(moreThanFits, body)).ShouldBe(StorageIsFull);
    }

    /// <summary>Returns the error NATS refused a message with, or null if it stored them all.</summary>
    private async Task<int?> HandleUntilRefusedAsync(int atMost, byte[]? body = null)
    {
        int? refusal = null;
        for (var message = 0; message < atMost && refusal is null; message++)
        {
            var answer = await Services.JetStream.PublishAsync(Subject, body ?? [1], cancellationToken: Cancellation);
            refusal = answer.Error?.ErrCode;
            if (refusal is null)
            {
                await Services.TerminateNextAsync(Stream, App);
            }
        }

        return refusal;
    }
}
