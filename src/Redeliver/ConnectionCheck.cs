using NATS.Client.Core;
using NATS.Client.JetStream;

namespace Redeliver;

/// <summary>
/// Asks NATS, each time, whether it and JetStream answer. The client's own view of the connection isn't enough: it
/// takes minutes to notice a server that has frozen.
/// </summary>
public sealed class ConnectionCheck(NatsConnection nats)
{
    /// <summary>
    /// Short enough that two checks and the page's 3 seconds between requests fit in the 10 seconds the page has to
    /// show a change.
    /// </summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(2);

    private readonly NatsJSContext _jetStream = new(nats);

    public async Task<ConnectionStatus> RunAsync(CancellationToken cancellationToken)
    {
        var state = ConnectionState.NotConnected;
        if (await AnswersAsync(async token => await nats.PingAsync(token), cancellationToken))
        {
            state = await AnswersAsync(async token => await _jetStream.GetAccountInfoAsync(token), cancellationToken)
                ? ConnectionState.Connected
                : ConnectionState.JetStreamNotAvailable;
        }

        return new ConnectionStatus(
            state,
            state == ConnectionState.NotConnected ? null : nats.ServerInfo?.Version);
    }

    private static async Task<bool> AnswersAsync(Func<CancellationToken, Task> ask, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        var answered = false;
        try
        {
            await ask(timeout.Token);
            answered = true;
        }
        catch (Exception problem) when (problem is NatsException or OperationCanceledException)
        {
            // Not answering is a result here, not a fault. The NATS client logs why it can't connect.
            cancellationToken.ThrowIfCancellationRequested();
        }

        return answered;
    }
}
