using System.Collections.Concurrent;

using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Whether a healthy mirror copies every message.</summary>
public sealed class MirrorCopyTests : MirrorTest
{
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task Every_message_terminated_at_once_is_copied_under_load(StreamConfigRetention retention)
    {
        const int count = 5000;
        await CreateStreamAsync(retention);
        await StartMirrorAsync();

        var terminating = TerminateAsync(count);
        var started = DateTimeOffset.UtcNow;
        var published = await PublishAtRateAsync(count, perSecond: 2000);
        var took = DateTimeOffset.UtcNow - started;
        await terminating;

        Report($"published {count / took.TotalSeconds:F0} messages a second");
        await WaitUntilCopiedAsync();
        await AssertCopiedAsync(published);
        await WaitUntilNothingIsHeldAsync();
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
