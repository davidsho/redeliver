using System.Text;

using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Acts as a team's services, which know nothing about Redeliver.</summary>
public sealed class ServiceDriver(RedeliverApp app) : IAsyncDisposable
{
    private readonly Services _services = new(app.Nats);
    private readonly Dictionary<string, int> _deliveriesAllowed = [];

    private string? _stream;
    private SentMessage? _lastMessage;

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

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private async Task SendAsync(string subject)
    {
        var body = $"message {Guid.NewGuid()}";
        var sequence = await _services.PublishAsync(subject, Encoding.UTF8.GetBytes(body));
        _lastMessage = new SentMessage(Stream, subject, sequence, body);
    }
}

public sealed record SentMessage(string Stream, string Subject, long Sequence, string Body);
