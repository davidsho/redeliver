using System.Collections.Concurrent;

using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Which messages a mirror copies, and which it misses.</summary>
public sealed class MirrorCopyTests : MirrorTest
{
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task Every_message_terminated_at_once_is_copied_at_over_1000_a_second(StreamConfigRetention retention)
    {
        const int count = 5000;
        await CreateStreamAsync(retention);
        await StartMirrorAsync();

        var terminating = TerminateAsync(count);
        var started = DateTimeOffset.UtcNow;
        var published = await PublishAsync(count, perSecond: 2000);
        var took = DateTimeOffset.UtcNow - started;
        await terminating;

        took.ShouldBeLessThan(TimeSpan.FromSeconds(count / 1000), "it should publish over 1,000 messages a second");
        await WaitUntilCopiedAsync();
        await AssertCopiedAsync(published);
        await WaitUntilNothingIsHeldAsync();
    }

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
        await PublishAsync(100, perSecond: 1000);
        var terminated = await TerminateDuringAsync(WaitUntilNothingIsHeldAsync);

        await WaitUntilCopiedAsync();
        (await ReadInfoAsync(Copy)).State.Messages.ShouldBe(700);
        Report($"given to the app a second time: {terminated - 100}");
        if (!killed)
        {
            terminated.ShouldBe(100, "the app shouldn't get what it handled before the restart");
        }
    }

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

    private async Task AssertCopiedAsync(ConcurrentDictionary<ulong, int> published)
    {
        var copy = await Services.JetStream.GetStreamAsync(Copy, cancellationToken: Cancellation);
        copy.Info.State.Messages.ShouldBe(published.Count);
        foreach (var (sequence, body) in published)
        {
            var copied = (await copy.GetAsync(new StreamMsgGetRequest { Seq = sequence }, Cancellation)).Message;
            BitConverter.ToInt32(copied.Data.Span).ShouldBe(body, $"message {sequence}");
        }
    }
}
