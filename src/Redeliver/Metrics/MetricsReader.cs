using System.Diagnostics;

using Redeliver.Failures;

namespace Redeliver.Metrics;

/// <summary>
/// Reads what the metrics say. Anyone who can reach their port can read them, so they hold no subject, username or
/// anything from a message.
/// </summary>
public sealed partial class MetricsReader(
    ConnectionCheck natsCheck,
    DatabaseCheck databaseCheck,
    UsableDatabase database,
    FailureSettings settings,
    FailureCapture capture,
    CapturedFailures captured,
    ILogger<MetricsReader> logger)
{
    /// <summary>As long as the checks can take, which run at the same time. The answer is due within 5 seconds.</summary>
    private static readonly TimeSpan TimeToCount = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Counts on a new connection after this long, because the network may have lost the old one without closing it.
    /// </summary>
    private static readonly TimeSpan TimeToCountAgain = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private readonly LatestProblem _latestProblem = new();

    private Task<List<ConsumerFailures>>? _count;
    private long _countedAt;

    public async Task<string> ReadAsync(CancellationToken cancellationToken)
    {
        var reading = Connections.ReadAsync(natsCheck, databaseCheck, cancellationToken);
        var (open, problem) = await TryCountOpenAsync(cancellationToken);
        var connections = await reading;
        LogIfNew(problem, connections.Database);

        var text = new PrometheusText();
        text.AddState(
            "redeliver_nats_connected",
            "Whether Redeliver can use NATS, with JetStream.",
            connections.Nats.State == ConnectionState.Connected);
        text.AddState(
            "redeliver_database_connected",
            "Whether Redeliver can use its database.",
            connections.Database.State == DatabaseState.Connected);
        text.AddState(
            "redeliver_capture_running",
            "Whether Redeliver is capturing new failures.",
            capture.Status.State == CaptureState.Running);
        var captures = captured.Read();
        text.AddCounter(
            "redeliver_captured_failures_total",
            "Failures captured since Redeliver started.",
            captures.Select(each => new ConsumerValue(each.Stream, each.Consumer, each.Count)));
        text.AddGauge(
            "redeliver_last_captured_failure_timestamp_seconds",
            "When Redeliver last captured a failure.",
            captures.Select(each => new ConsumerValue(each.Stream, each.Consumer, each.LastAt.ToUnixTimeSeconds())));
        if (open is not null)
        {
            text.AddGauge(
                "redeliver_open_failures",
                "Open failures. Left out while they can't be read from the database.",
                open.Select(each => new ConsumerValue(each.Stream, each.Consumer, each.Count)));
        }

        return text.ToString();
    }

    /// <summary>Returns no counts, but why, if the database can't be read in time.</summary>
    private async Task<(List<ConsumerFailures>? Open, Exception? Problem)> TryCountOpenAsync(
        CancellationToken cancellationToken)
    {
        List<ConsumerFailures>? open = null;
        Exception? problem = null;
        try
        {
            open = await CountOpenAsync().WaitAsync(TimeToCount, cancellationToken);
        }
        catch (TimeoutException caught)
        {
            problem = new TimeoutException(
                $"PostgreSQL didn't count the open failures within {TimeToCount.TotalSeconds} seconds.", caught);
        }
        catch (Exception caught) when (caught is RefusedException || DatabaseCheck.IsFromPostgres(caught))
        {
            problem = caught;
        }

        return (open, problem);
    }

    /// <summary>
    /// Callers that ask at the same time share one query, so that a slow database gets few of them. It is never
    /// cancelled, for the reason given in <see cref="DatabaseCheck"/>.
    /// </summary>
    private Task<List<ConsumerFailures>> CountOpenAsync()
    {
        lock (_lock)
        {
            if (_count is null or { IsCompleted: true } || Stopwatch.GetElapsedTime(_countedAt) > TimeToCountAgain)
            {
                _countedAt = Stopwatch.GetTimestamp();
                _count = KeptFailures.CountOpenAsync(database, settings, CancellationToken.None);
            }

            return _count;
        }
    }

    /// <summary>While the database can't be used at all, DatabaseCheck logs why.</summary>
    private void LogIfNew(Exception? problem, DatabaseStatus status)
    {
        var isWorthLogging = problem is not (null or RefusedException) && status.State == DatabaseState.Connected;
        lock (_lock)
        {
            if (_latestProblem.IsNew(isWorthLogging ? problem!.Message : null))
            {
                LogProblem(problem!);
            }
        }
    }

    [LoggerMessage(LogLevel.Warning, "The metrics leave out the open failures, because they can't be read")]
    private partial void LogProblem(Exception problem);
}
