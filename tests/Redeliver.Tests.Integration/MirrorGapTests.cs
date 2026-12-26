using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What a mirror misses while it has no consumer.</summary>
public sealed class MirrorGapTests : MirrorTest
{
    /// <summary>NATS replaces the consumer by itself, but only after several seconds.</summary>
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task Messages_handled_while_the_mirror_has_no_consumer_are_missed_without_an_error(
        StreamConfigRetention retention)
    {
        await CreateStreamAsync(retention);
        await StartMirrorAsync();
        await HandleAsync(100);
        await WaitUntilCopiedAsync();
        await WaitUntilNothingIsHeldAsync();

        await Services.JetStream.DeleteConsumerAsync(Stream, (await FindMirrorConsumerAsync())!, Cancellation);
        await HandleAsync(100);
        await WaitUntilAsync("the mirror has a consumer", async () => await FindMirrorConsumerAsync() is not null);
        await HandleAsync(100);

        await WaitUntilCopiedAsync();
        var copy = await ReadInfoAsync(Copy);
        copy.State.Messages.ShouldBe(200);
        copy.Mirror!.Lag.ShouldBe(0);
        copy.Mirror.Error.ShouldBeNull();
    }
}
