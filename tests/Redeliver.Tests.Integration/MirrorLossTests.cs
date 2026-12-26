using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>How limits on a stream and on its mirror can lose messages.</summary>
public sealed class MirrorLossTests : MirrorTest
{
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue, false)]
    [InlineData(StreamConfigRetention.Workqueue, true)]
    [InlineData(StreamConfigRetention.Interest, false)]
    [InlineData(StreamConfigRetention.Interest, true)]
    public async Task A_stream_that_drops_its_oldest_messages_loses_unhandled_ones_only_with_a_mirror(
        StreamConfigRetention retention, bool isMirrored)
    {
        const int limit = 200;
        await CreateStreamAsync(retention, stream => stream.MaxMsgs = limit);
        if (isMirrored)
        {
            await StartMirrorAsync();
        }

        await Services.PublishAsync(Subject, [1]);
        // The app has it but isn't done with it.
        await Services.NextAsync(Stream, App);
        // In turns, so that the app never has many left to handle.
        for (var turn = 0; turn < 3; turn++)
        {
            await HandleAsync(limit / 2);
        }

        var first = (await ReadInfoAsync(Stream)).State.FirstSeq;
        if (isMirrored)
        {
            first.ShouldBeGreaterThan(1ul);
        }
        else
        {
            first.ShouldBe(1ul);
        }
    }

    [Fact]
    public async Task The_age_of_a_copied_message_counts_from_when_it_was_published()
    {
        await CreateStreamAsync(StreamConfigRetention.Workqueue);
        await Services.PublishAsync(Subject, [1]);
        await Task.Delay(TimeSpan.FromSeconds(8), Cancellation);
        await StartMirrorAsync(copy => copy.MaxAge = TimeSpan.FromSeconds(10));
        await WaitUntilCopiedAsync();
        await Services.PublishAsync(Subject, [2]);

        await WaitUntilAsync("the first copy is gone", async () => (await ReadInfoAsync(Copy)).State.FirstSeq == 2);

        (await ReadInfoAsync(Copy)).State.Messages.ShouldBe(1, "the message published later is still there");
    }
}
