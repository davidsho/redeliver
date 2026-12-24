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

    public ValueTask DisposeAsync() => _nats.DisposeAsync();

    private async Task<INatsJSMsg<byte[]>> NextAsync(string stream, string consumer)
    {
        var found = await JetStream.GetConsumerAsync(stream, consumer, Cancellation);
        return await found.NextAsync<byte[]>(cancellationToken: Cancellation)
            ?? throw new InvalidOperationException($"{consumer} has no message to handle.");
    }
}
