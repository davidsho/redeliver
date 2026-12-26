using System.Diagnostics;

using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>When a mirror makes the user's stream keep messages the app has finished with, and what that blocks.</summary>
public sealed class MirrorHoldTests : MirrorTest
{
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_paused_mirror_holds_every_message_but_the_app_carries_on(StreamConfigRetention retention)
    {
        const int count = 5000;
        await CreateStreamAsync(retention);
        await TimeAppAsync("no mirror", count);
        await StartMirrorAsync();
        await TimeAppAsync("mirror running", count);
        await WaitUntilCopiedAsync();
        await WaitUntilNothingIsHeldAsync();

        await PauseMirrorAsync();
        await TimeAppAsync("mirror paused", count);

        (await CountPendingAsync()).ShouldBe(0ul);
        (await CountHeldAsync()).ShouldBe(count);
        (await ReadInfoAsync(Copy)).Mirror!.Lag.ShouldBe(0, "NATS doesn't count what a paused mirror has to copy");

        await ResumeMirrorAsync();
        await WaitUntilNothingIsHeldAsync();
        await WaitUntilCopiedAsync();
    }

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_healthy_mirror_holds_at_most_about_1000_messages(StreamConfigRetention retention)
    {
        await CreateStreamAsync(retention);
        await StartMirrorAsync();
        var most = 0L;

        for (var message = 0; message < MostHeldWhenHealthy * 5 / 2; message++)
        {
            await HandleAsync(1);
            most = Math.Max(most, await CountHeldAsync());
        }

        Report($"most held: {most}");
        most.ShouldBeInRange(MostHeldWhenHealthy / 2, MostHeldWhenHealthy * 11 / 10);
    }

    private async Task TimeAppAsync(string when, int count)
    {
        var publishing = Stopwatch.StartNew();
        await PublishAtRateAsync(count, perSecond: int.MaxValue);
        publishing.Stop();
        var terminating = Stopwatch.StartNew();
        await TerminateAsync(count);
        Report($"{when}: published in {publishing.ElapsedMilliseconds} ms, terminated in {terminating.ElapsedMilliseconds} ms");
    }
}
