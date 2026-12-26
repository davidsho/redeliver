namespace Redeliver;

/// <summary>
/// Logs whether Redeliver can use a server it needs. That is checked every few seconds, so each problem is logged once,
/// until the server can be used again. Servers often start at the same time as Redeliver, so one that isn't there yet
/// becomes a problem only after a while.
/// </summary>
internal sealed partial class ServerLog(string server, TimeProvider clock, ILogger logger)
{
    private static readonly TimeSpan TimeToStart = TimeSpan.FromSeconds(30);

    private readonly DateTimeOffset _startedAt = clock.GetUtcNow();

    /// <summary>
    /// All of them and not only the last, because the reason can alternate, such as between two addresses of a server.
    /// </summary>
    private readonly HashSet<string> _loggedProblems = [];

    private bool _isUsable;
    private bool _hasBeenUsable;
    private bool _saysItWaits;

    public void ReportUsable()
    {
        if (!_isUsable)
        {
            LogConnected(server);
        }

        _isUsable = true;
        _hasBeenUsable = true;
        _loggedProblems.Clear();
    }

    /// <summary>A server that answers but can't be used isn't starting, so waiting for it wouldn't help.</summary>
    public void ReportProblem(string description, Exception? cause, bool mayBeStarting)
    {
        _isUsable = false;
        if (mayBeStarting && !_hasBeenUsable && clock.GetUtcNow() - _startedAt < TimeToStart)
        {
            if (!_saysItWaits)
            {
                LogWaiting(server);
            }

            _saysItWaits = true;
        }
        else if (_loggedProblems.Add($"{description}: {cause?.GetBaseException().Message}"))
        {
            LogProblem(cause, server, description);
        }
    }

    [LoggerMessage(LogLevel.Information, "Waiting for {Server}")]
    private partial void LogWaiting(string server);

    [LoggerMessage(LogLevel.Information, "Connected to {Server}")]
    private partial void LogConnected(string server);

    [LoggerMessage(LogLevel.Warning, "Redeliver can't use {Server}: {Description}")]
    private partial void LogProblem(Exception? cause, string server, string description);
}
