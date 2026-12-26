using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What a mirror copies after NATS restarts.</summary>
public sealed class MirrorRestartTests : MirrorTest
{
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue, false)]
    [InlineData(StreamConfigRetention.Workqueue, true)]
    [InlineData(StreamConfigRetention.Interest, false)]
    [InlineData(StreamConfigRetention.Interest, true)]
    public async Task After_a_restart_the_mirror_copies_what_it_had_not_reached(
        StreamConfigRetention retention, bool killed)
    {
        await CreateStreamAsync(retention);
        await StartMirrorAsync();
        await HandleAsync(100);
        await WaitUntilCopiedAsync();
        await PauseMirrorAsync();
        await HandleAsync(500);

        await (killed
            ? Nats.KillAndRestartAsync(NatsServer.WithJetStream)
            : Nats.RestartAsync(NatsServer.WithJetStream));
        await WaitUntilAsync("the mirror has a consumer", async () => await FindMirrorConsumerAsync() is not null);
        await ResumeMirrorAsync();
        await PublishAtRateAsync(100, perSecond: 1000);
        var terminated = await TerminateDuringAsync(WaitUntilNothingIsHeldAsync);

        await WaitUntilCopiedAsync();
        (await ReadInfoAsync(Copy)).State.Messages.ShouldBe(700);
        Report($"given to the app a second time: {terminated - 100}");
        if (!killed)
        {
            terminated.ShouldBe(100, "the app shouldn't get what it handled before the restart");
        }
    }
}
