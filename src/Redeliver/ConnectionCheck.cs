using NATS.Client.Core;
using NATS.Client.JetStream;

namespace Redeliver;

/// <summary>
/// Asks NATS whether it and JetStream answer. The client's own view of the connection isn't enough: it takes minutes to
/// notice a server that has frozen. Callers that ask at the same time share one check, so that an older answer can't
/// be logged after a newer one.
/// </summary>
public sealed class ConnectionCheck(
    NatsConnection nats, NatsClientLog clientLog, TimeProvider clock, ILogger<ConnectionCheck> logger)
{
    /// <summary>
    /// Short enough that two checks and the page's 3 seconds between requests fit in the 10 seconds the page has to
    /// show a change.
    /// </summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(2);

    private readonly Lock _lock = new();
    private readonly NatsJSContext _jetStream = new(nats);
    private readonly ServerLog _log = new("NATS", clock, logger);

    private Task<ConnectionStatus>? _check;
    private volatile bool _wasAnswering;

    /// <summary>
    /// Whether NATS, and JetStream unless it is off, answered the last check. If not, this logs it, so nothing else
    /// needs to log what fails because of it.
    /// </summary>
    public bool WasAnswering => _wasAnswering;

    /// <summary>Asks again, for when something has just failed and the last check may not have noticed yet.</summary>
    public async Task<bool> IsAnsweringAsync(CancellationToken cancellationToken)
    {
        await RunAsync(cancellationToken);
        return _wasAnswering;
    }

    public Task<ConnectionStatus> RunAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_check is null or { IsCompleted: true })
            {
                _check = CheckAsync();
            }

            return _check.WaitAsync(cancellationToken);
        }
    }

    private async Task<ConnectionStatus> CheckAsync()
    {
        var state = ConnectionState.NotConnected;
        var problem = await FindProblemAsync(async token => await nats.PingAsync(token));
        if (problem is null)
        {
            clientLog.ClearConnectProblem();
            problem = await FindProblemAsync(async token => await _jetStream.GetAccountInfoAsync(token));
            state = problem is null ? ConnectionState.Connected : ConnectionState.JetStreamNotAvailable;
        }
        else if (problem is TimeoutException or { InnerException: null })
        {
            // It doesn't say why, but the client may have logged it.
            problem = clientLog.ConnectProblem ?? problem;
        }

        Report(problem, state);
        return new ConnectionStatus(
            state,
            state == ConnectionState.NotConnected ? null : nats.ServerInfo?.Version);
    }

    /// <summary>Returns why NATS didn't answer, or null if it did.</summary>
    private static async Task<Exception?> FindProblemAsync(Func<CancellationToken, Task> ask)
    {
        using var timeout = new CancellationTokenSource(TimeToAnswer);
        Exception? problem = null;
        try
        {
            await ask(timeout.Token);
        }
        catch (Exception caught) when (JetStreamErrors.IsFromNats(caught))
        {
            problem = caught is OperationCanceledException
                ? new TimeoutException($"NATS didn't answer within {TimeToAnswer.TotalSeconds} seconds.", caught)
                : caught;
        }

        return problem;
    }

    private void Report(Exception? problem, ConnectionState state)
    {
        // A cluster accepts connections before its JetStream answers. A server without JetStream says so when it connects.
        _wasAnswering = state == ConnectionState.Connected
            || (state == ConnectionState.JetStreamNotAvailable && nats.ServerInfo is { JetStreamAvailable: false });
        if (problem is null)
        {
            _log.ReportUsable();
        }
        else
        {
            _log.ReportProblem(state.ToString(), problem, mayBeStarting: !_wasAnswering);
        }
    }
}
