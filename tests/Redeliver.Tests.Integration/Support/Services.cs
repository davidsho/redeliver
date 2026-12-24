using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>A team's own services: streams, consumers and the messages they fail to handle.</summary>
public sealed class Services : IAsyncDisposable
{
    private readonly NatsConnection _nats;

    public Services(NatsServer server)
        : this(NatsOpts.Default with { Url = server.Url })
    {
    }

    public Services(NatsOpts options)
    {
        _nats = new NatsConnection(options);
        JetStream = new NatsJSContext(_nats);
    }

    public NatsJSContext JetStream { get; }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Creates a stream that stores every subject starting with its name, replacing any there is.</summary>
    public async Task CreateStreamAsync(
        string stream, StreamConfigRetention retention = StreamConfigRetention.Limits)
    {
        await DeleteStreamIfAnyAsync(stream);
        await JetStream.CreateStreamAsync(
            new StreamConfig(stream, [$"{stream}.>"]) { Retention = retention }, Cancellation);
    }

    /// <summary>Replaces any stream with the same name.</summary>
    public async Task CreateStreamAsync(StreamConfig stream)
    {
        await DeleteStreamIfAnyAsync(stream.Name!);
        await JetStream.CreateStreamAsync(stream, Cancellation);
    }

    /// <summary>Without filters, the consumer takes every message in the stream.</summary>
    public async Task AddConsumerAsync(string stream, string consumer, int deliveries = -1, params string[] filters) =>
        await JetStream.CreateOrUpdateConsumerAsync(
            stream,
            new ConsumerConfig(consumer)
            {
                MaxDeliver = deliveries,
                FilterSubject = filters.Length == 1 ? filters[0] : null,
                FilterSubjects = filters.Length > 1 ? filters : null
            },
            Cancellation);

    /// <summary>Returns the message's sequence.</summary>
    public async Task<long> PublishAsync(string subject, byte[] body, NatsHeaders? headers = null)
    {
        var stored = await JetStream.PublishAsync(subject, body, headers: headers, cancellationToken: Cancellation);
        stored.EnsureSuccess();
        return (long)stored.Seq;
    }

    public async Task AcknowledgeNextAsync(string stream, string consumer) =>
        await (await NextAsync(stream, consumer)).AckAsync(new AckOpts { DoubleAck = true }, Cancellation);

    /// <summary>Terminates the consumer's next message.</summary>
    public async Task TerminateNextAsync(string stream, string consumer, string? reason = null)
    {
        var message = await NextAsync(stream, consumer);
        await message.AckTerminateAsync(new AckOpts { DoubleAck = true, TerminateReason = reason }, Cancellation);
    }

    /// <summary>
    /// Rejects the consumer's next message as often as the limit allows, then asks for another, because only then
    /// does NATS announce the failure.
    /// </summary>
    public async Task RejectNextAsync(string stream, string consumer, int deliveries)
    {
        for (var delivery = 0; delivery < deliveries; delivery++)
        {
            await (await NextAsync(stream, consumer)).NakAsync(new AckOpts { DoubleAck = true }, Cancellation);
        }

        var found = await JetStream.GetConsumerAsync(stream, consumer, Cancellation);
        await found.NextAsync<byte[]>(
            opts: new NatsJSNextOpts { Expires = TimeSpan.FromSeconds(1) }, cancellationToken: Cancellation);
    }

    public async Task DeleteMessageAsync(string stream, long sequence)
    {
        var found = await JetStream.GetStreamAsync(stream, cancellationToken: Cancellation);
        await found.DeleteMessageAsync(new StreamMsgDeleteRequest { Seq = (ulong)sequence }, Cancellation);
    }

    public async Task DeleteStreamIfAnyAsync(string stream)
    {
        try
        {
            await JetStream.DeleteStreamAsync(stream, Cancellation);
        }
        catch (NatsJSApiException problem) when (problem.Error.Code == 404)
        {
            // There is none.
        }
    }

    /// <summary>Returns what the stream holds, oldest first.</summary>
    public async Task<IReadOnlyList<StoredMessage>> ReadAllAsync(string stream)
    {
        var found = await JetStream.GetStreamAsync(stream, cancellationToken: Cancellation);
        var messages = new List<StoredMessage>();
        // The first is 0 in a stream that never had a message, and NATS has no message 0.
        for (var sequence = Math.Max(1, found.Info.State.FirstSeq); sequence <= found.Info.State.LastSeq; sequence++)
        {
            messages.Add((await found.GetAsync(new StreamMsgGetRequest { Seq = sequence }, Cancellation)).Message);
        }

        return messages;
    }

    /// <summary>Everything about a stream and its consumer that reading could change.</summary>
    public async Task<StreamPosition> ReadPositionAsync(string stream, string consumer)
    {
        var state = (await JetStream.GetStreamAsync(stream, cancellationToken: Cancellation)).Info.State;
        var info = (await JetStream.GetConsumerAsync(stream, consumer, Cancellation)).Info;
        return new StreamPosition(
            state.Messages, state.FirstSeq, state.LastSeq, state.ConsumerCount,
            info.Delivered.StreamSeq, info.Delivered.ConsumerSeq, info.AckFloor.StreamSeq,
            info.NumPending, info.NumAckPending, info.NumRedelivered);
    }

    public async Task WaitForStreamAsync(string stream)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        var names = new List<string>();
        while (!names.Contains(stream))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
            await foreach (var name in JetStream.ListStreamNamesAsync(cancellationToken: timeout.Token))
            {
                names.Add(name);
            }
        }
    }

    public async Task<INatsJSMsg<byte[]>> NextAsync(string stream, string consumer)
    {
        var found = await JetStream.GetConsumerAsync(stream, consumer, Cancellation);
        return await found.NextAsync<byte[]>(cancellationToken: Cancellation)
            ?? throw new InvalidOperationException($"{consumer} has no message to handle.");
    }

    public ValueTask DisposeAsync() => _nats.DisposeAsync();
}

/// <summary>What a stream holds, and how far its consumer is.</summary>
public sealed record StreamPosition(
    long Messages,
    ulong First,
    ulong Last,
    long Consumers,
    ulong DeliveredMessage,
    ulong Deliveries,
    ulong AcknowledgedMessage,
    ulong Pending,
    long Unanswered,
    long Redelivered);
