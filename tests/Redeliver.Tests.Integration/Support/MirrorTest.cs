using System.Collections.Concurrent;
using System.Diagnostics;

using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// What a NATS mirror does to the stream it copies. These tests check NATS, not Redeliver, and docs/keep-a-copy.md
/// reports their results. If one fails on a newer NATS, the behaviour changed and that page needs updating.
/// </summary>
public abstract class MirrorTest : IAsyncLifetime
{
    protected const string Stream = "ORDERS";
    protected const string Subject = "ORDERS.created";
    protected const string App = "billing";
    protected const string Copy = "COPY";

    /// <summary>How many messages the mirror's consumer sends before it waits: its max_ack_pending.</summary>
    protected const int MostHeldWhenHealthy = 1000;

    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);

    protected NatsServer Nats { get; private set; } = null!;

    protected Services Services { get; private set; } = null!;

    protected static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Nats = await NatsServer.StartNewAsync();
        Services = new Services(Nats);
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Nats.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected static void Report(string line) => TestContext.Current.TestOutputHelper!.WriteLine(line);

    protected static async Task WaitUntilAsync(string expected, Func<Task<bool>> isTrueAsync)
    {
        var waited = Stopwatch.StartNew();
        while (!await isTrueAsync())
        {
            if (waited.Elapsed > LongestWait)
            {
                throw new TimeoutException($"Waited {LongestWait.TotalSeconds} seconds until {expected}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
        }
    }

    protected async Task CreateStreamAsync(StreamConfigRetention retention, Action<StreamConfig>? change = null)
    {
        var stream = new StreamConfig(Stream, [$"{Stream}.>"]) { Retention = retention };
        change?.Invoke(stream);
        await Services.CreateStreamAsync(stream);
        await Services.AddConsumerAsync(Stream, App);
    }

    protected async Task CreateMirrorAsync(Action<StreamConfig>? change = null)
    {
        var mirror = new StreamConfig { Name = Copy, Mirror = new StreamSource { Name = Stream } };
        change?.Invoke(mirror);
        await Services.JetStream.CreateStreamAsync(mirror, Cancellation);
    }

    protected async Task StartMirrorAsync(Action<StreamConfig>? change = null)
    {
        await CreateMirrorAsync(change);
        await WaitUntilAsync("the mirror has a consumer", async () => await FindMirrorConsumerAsync() is not null);
    }

    protected async Task<string?> FindMirrorConsumerAsync()
    {
        var names = new List<string>();
        await foreach (var name in Services.JetStream.ListConsumerNamesAsync(Stream, Cancellation))
        {
            names.Add(name);
        }

        return names.SingleOrDefault(name => name.StartsWith("JS_MIRROR_", StringComparison.Ordinal));
    }

    protected async Task PauseMirrorAsync() =>
        await Services.JetStream.PauseConsumerAsync(
            Stream, (await FindMirrorConsumerAsync())!, DateTimeOffset.UtcNow.AddHours(1), Cancellation);

    protected async Task ResumeMirrorAsync() =>
        await Services.JetStream.ResumeConsumerAsync(Stream, (await FindMirrorConsumerAsync())!, Cancellation);

    protected async Task<StreamInfo> ReadInfoAsync(string stream) =>
        (await Services.JetStream.GetStreamAsync(stream, cancellationToken: Cancellation)).Info;

    protected async Task<long> CountHeldAsync() => (await ReadInfoAsync(Stream)).State.Messages;

    protected async Task<ulong> CountPendingAsync(string consumer = App) =>
        (await Services.JetStream.GetConsumerAsync(Stream, consumer, Cancellation)).Info.NumPending;

    protected Task WaitUntilCopiedAsync() =>
        WaitUntilAsync(
            "the copy has reached the stream's last message",
            async () => (await ReadInfoAsync(Copy)).State.LastSeq == (await ReadInfoAsync(Stream)).State.LastSeq);

    protected Task WaitUntilNothingIsHeldAsync() =>
        WaitUntilAsync("the stream is empty", async () => await CountHeldAsync() == 0);

    /// <summary>Publishes at a steady rate. Returns the body stored at each sequence.</summary>
    protected async Task<ConcurrentDictionary<ulong, int>> PublishAtRateAsync(int count, int perSecond)
    {
        const int together = 10;
        var stored = new ConcurrentDictionary<ulong, int>();
        var elapsed = Stopwatch.StartNew();
        foreach (var batch in Enumerable.Range(0, count).Chunk(together))
        {
            await Task.WhenAll(batch.Select(async number =>
            {
                var answer = await Services.JetStream.PublishAsync(
                    Subject, BitConverter.GetBytes(number), cancellationToken: Cancellation);
                answer.EnsureSuccess();
                stored[answer.Seq] = number;
            }));
            var due = TimeSpan.FromSeconds((batch[^1] + 1.0) / perSecond);
            await Task.Delay(due > elapsed.Elapsed ? due - elapsed.Elapsed : TimeSpan.Zero, Cancellation);
        }

        return stored;
    }

    /// <summary>Publishes messages and has the app terminate each one, so that only a mirror still needs them.</summary>
    protected async Task HandleAsync(int count)
    {
        for (var message = 0; message < count; message++)
        {
            await Services.PublishAsync(Subject, [1]);
        }

        await TerminateAsync(count);
    }

    protected async Task TerminateAsync(int count)
    {
        var consumer = await Services.JetStream.GetConsumerAsync(Stream, App, Cancellation);
        await foreach (var message in consumer.ConsumeAsync<byte[]>(cancellationToken: Cancellation).Take(count))
        {
            await message.AckTerminateAsync(new AckOpts { DoubleAck = true }, Cancellation);
        }
    }

    /// <summary>Has the app terminate whatever it is given while something else happens. Returns how many.</summary>
    protected async Task<int> TerminateDuringAsync(Func<Task> somethingElseAsync)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var terminating = TerminateUntilStoppedAsync();

        await somethingElseAsync();

        await stop.CancelAsync();
        return await terminating;

        async Task<int> TerminateUntilStoppedAsync()
        {
            var terminated = 0;
            var consumer = await Services.JetStream.GetConsumerAsync(Stream, App, Cancellation);
            try
            {
                await foreach (var message in consumer.ConsumeAsync<byte[]>(cancellationToken: stop.Token))
                {
                    await message.AckTerminateAsync(new AckOpts { DoubleAck = true }, Cancellation);
                    terminated++;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // Told to stop.
            }

            return terminated;
        }
    }
}
