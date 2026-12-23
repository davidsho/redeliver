using NATS.Client.Core;
using NATS.Client.JetStream;

namespace Redeliver;

/// <summary>
/// Asks NATS, each time, whether it and JetStream answer. The client's own view of the connection isn't enough: it
/// takes minutes to notice a server that has frozen.
/// </summary>
public sealed partial class ConnectionCheck(NatsConnection nats, ILogger<ConnectionCheck> logger)
{
    /// <summary>
    /// Short enough that two checks and the page's 3 seconds between requests fit in the 10 seconds the page has to
    /// show a change.
    /// </summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(2);

    private readonly NatsJSContext _jetStream = new(nats);

    private string? _loggedProblem;

    public async Task<ConnectionStatus> RunAsync(CancellationToken cancellationToken)
    {
        var state = ConnectionState.NotConnected;
        var problem = await FindProblemAsync(async token => await nats.PingAsync(token), cancellationToken);
        if (problem is null)
        {
            problem = await FindProblemAsync(
                async token => await _jetStream.GetAccountInfoAsync(token), cancellationToken);
            state = problem is null ? ConnectionState.Connected : ConnectionState.JetStreamNotAvailable;
        }

        LogIfChanged(problem, state);
        return new ConnectionStatus(
            state,
            state == ConnectionState.NotConnected ? null : nats.ServerInfo?.Version);
    }

    /// <summary>Returns why NATS didn't answer, or null if it did.</summary>
    private static async Task<Exception?> FindProblemAsync(Func<CancellationToken, Task> ask, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        Exception? problem = null;
        try
        {
            await ask(timeout.Token);
        }
        catch (Exception caught) when (caught is NatsException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            problem = caught is OperationCanceledException
                ? new TimeoutException($"NATS didn't answer within {TimeToAnswer.TotalSeconds} seconds.", caught)
                : caught;
        }

        return problem;
    }

    /// <summary>The page asks every few seconds, so a problem is logged when it starts or changes, not each time.</summary>
    private void LogIfChanged(Exception? problem, ConnectionState state)
    {
        var description = problem is null ? null : $"{state}: {problem.Message}";
        if (problem is not null && description != _loggedProblem)
        {
            LogProblem(problem, state);
        }

        _loggedProblem = description;
    }

    [LoggerMessage(LogLevel.Warning, "The connection check failed: {State}")]
    private partial void LogProblem(Exception problem, ConnectionState state);
}
