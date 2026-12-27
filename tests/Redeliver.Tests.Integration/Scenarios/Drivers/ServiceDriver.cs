using System.Text;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Acts as a team's services, which know nothing about Redeliver.</summary>
public sealed class ServiceDriver(RedeliverApp app) : IAsyncDisposable
{
    public const string OwnStream = "REDELIVER_FAILURES";

    private readonly Services _services = new(app.Nats);
    private readonly Dictionary<string, int> _deliveriesAllowed = [];

    private string? _stream;
    private SentMessage? _lastMessage;
    private StreamPosition? _position;
    private INatsSub<string>? _listener;

    public SentMessage LastMessage =>
        _lastMessage ?? throw new InvalidOperationException("No earlier step in the scenario sent a message.");

    private string Stream =>
        _stream ?? throw new InvalidOperationException("No earlier step in the scenario created a stream.");

    public async Task CreateStreamAsync(string stream)
    {
        await _services.CreateStreamAsync(stream);
        _stream = stream;
    }

    public async Task CreateWorkQueueAsync(string stream, string consumer)
    {
        await _services.CreateStreamAsync(stream, StreamConfigRetention.Workqueue);
        await _services.AddConsumerAsync(stream, consumer);
        _stream = stream;
    }

    /// <summary>Its consumer has acknowledged the first of 4 messages, and has the second but hasn't answered yet.</summary>
    public async Task CreateBusyStreamAsync(string retention, string stream, string consumer)
    {
        await _services.CreateStreamAsync(stream, retention switch
        {
            "limits" => StreamConfigRetention.Limits,
            "work-queue" => StreamConfigRetention.Workqueue,
            "interest" => StreamConfigRetention.Interest,
            _ => throw new ArgumentOutOfRangeException(nameof(retention), retention, "There is no such retention.")
        });
        _stream = stream;
        await _services.AddConsumerAsync(stream, consumer);
        await SendAsync(4);
        await _services.AcknowledgeNextAsync(stream, consumer);
        await _services.NextAsync(stream, consumer);
        _position = await _services.ReadPositionAsync(stream, consumer);
    }

    public async Task AddConsumerAsync(string consumer, int deliveries, string? stream = null)
    {
        await _services.AddConsumerAsync(stream ?? Stream, consumer, deliveries);
        _deliveriesAllowed[consumer] = deliveries;
    }

    public Task AddFilteredConsumerAsync(string stream, string consumer, string subject) =>
        _services.AddConsumerAsync(stream, consumer, filters: subject);

    public async Task FailUntilTheLimitAsync(string consumer, string subject)
    {
        await SendAsync(subject);
        await _services.RejectNextAsync(Stream, consumer, _deliveriesAllowed[consumer]);
    }

    /// <summary>Sends one message, which each of the consumers terminates.</summary>
    public async Task TerminateAsync(string[] consumers, string? subject = null, string? reason = null)
    {
        await SendAsync(subject ?? $"{Stream}.created");
        foreach (var consumer in consumers)
        {
            await _services.TerminateNextAsync(Stream, consumer, reason);
        }
    }

    public Task DeleteLastMessageAsync(string stream) => _services.DeleteMessageAsync(stream, LastMessage.Sequence);

    public Task DeleteMessageAsync(string stream, long sequence) => _services.DeleteMessageAsync(stream, sequence);

    public Task DeleteStreamAsync(string stream) => _services.DeleteStreamIfAnyAsync(stream);

    public async Task SendAsync(int count)
    {
        for (var message = 0; message < count; message++)
        {
            await SendAsync($"{Stream}.created");
        }
    }

    public async Task SendAsync(string subject)
    {
        var body = $"message {Guid.NewGuid()}";
        var sequence = await _services.PublishAsync(subject, Encoding.UTF8.GetBytes(body));
        _lastMessage = new SentMessage(Stream, subject, sequence, body);
    }

    public Task RequireOwnStreamAsync() => _services.WaitForStreamAsync(OwnStream);

    public async Task AssertUnchangedAsync(string stream, string consumer) =>
        (await _services.ReadPositionAsync(stream, consumer)).ShouldBe(
            _position ?? throw new InvalidOperationException("No earlier step in the scenario created a busy consumer."));

    public async Task AssertReceivesNextAsync(string consumer, long sequence) =>
        ((long)(await _services.NextAsync(Stream, consumer)).Metadata!.Value.Sequence.Stream).ShouldBe(sequence);

    public async Task AssertReceivesAgainAsync(string consumer)
    {
        var message = await _services.NextAsync(Stream, consumer);
        message.Subject.ShouldBe(LastMessage.Subject);
        Encoding.UTF8.GetString(message.Data!).ShouldBe(LastMessage.Body);
    }

    public async Task AssertReceivesAsync(string consumer, string body) =>
        Encoding.UTF8.GetString((await _services.NextAsync(Stream, consumer)).Data!).ShouldBe(body);

    public async Task AssertReceivesSubjectAsync(string consumer, string subject) =>
        (await _services.NextAsync(Stream, consumer)).Subject.ShouldBe(subject);

    public async Task AssertStillStoredAsync(string stream) =>
        (await _services.ReadAllAsync(stream)).ShouldContain(message => (long)message.Seq == LastMessage.Sequence);

    /// <summary>Listens to a subject without a stream.</summary>
    public async Task ListenAsync(string subject)
    {
        _listener = await _services.JetStream.Connection.SubscribeCoreAsync<string>(subject);
        await _services.JetStream.Connection.PingAsync();
    }

    public async Task AssertHeardAsync(string body)
    {
        var listener = _listener ?? throw new InvalidOperationException("No earlier step in the scenario listens.");
        await _services.JetStream.Connection.PingAsync();
        listener.Msgs.TryRead(out var message).ShouldBeTrue("The service should have received the message");
        message.Data.ShouldBe(body);
    }

    /// <summary>NATS has forgotten the listener once this returns, so that no later scenario finds it there.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_listener is not null)
        {
            await _listener.DisposeAsync();
            await _services.JetStream.Connection.PingAsync();
        }

        await _services.DisposeAsync();
    }
}

public sealed record SentMessage(string Stream, string Subject, long Sequence, string Body);
