using Redeliver.Failures;

namespace Redeliver.Metrics;

/// <summary>
/// Reads what the metrics say. Anyone who can reach their port can read them, so they hold no subject, username or
/// anything from a message.
/// </summary>
public sealed class MetricsReader(
    ConnectionCheck natsCheck,
    DatabaseCheck databaseCheck,
    UsableDatabase database,
    FailureSettings settings,
    FailureCapture capture,
    CapturedFailures captured)
{
    /// <summary>As long as the checks can take, which run at the same time. The answer is due within 5 seconds.</summary>
    private static readonly TimeSpan TimeToCount = TimeSpan.FromSeconds(4);

    private readonly Lock _lock = new();

    private Task<List<ConsumerFailures>>? _count;

    public async Task<string> ReadAsync(CancellationToken cancellationToken)
    {
        var reading = Connections.ReadAsync(natsCheck, databaseCheck, cancellationToken);
        var open = await TryCountOpenAsync(cancellationToken);
        var connections = await reading;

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
        text.AddCounter(
            "redeliver_captured_failures_total", "Failures captured since Redeliver started.", captured.Counts);
        if (open is not null)
        {
            text.AddGauge(
                "redeliver_open_failures", "Open failures. Left out while the database can't be read.", open);
        }

        return text.ToString();
    }

    /// <summary>Returns null if the database can't be read in time. DatabaseCheck logs why.</summary>
    private async Task<List<ConsumerFailures>?> TryCountOpenAsync(CancellationToken cancellationToken)
    {
        List<ConsumerFailures>? open = null;
        try
        {
            open = await CountOpenAsync().WaitAsync(TimeToCount, cancellationToken);
        }
        catch (Exception problem) when (problem is RefusedException || DatabaseCheck.IsFromPostgres(problem))
        {
            // Left out, because 0 would say that nothing has failed.
        }

        return open;
    }

    /// <summary>
    /// Callers that ask at the same time share one query, so that a slow database gets no more of them. It is never
    /// cancelled, for the reason given in <see cref="DatabaseCheck"/>.
    /// </summary>
    private Task<List<ConsumerFailures>> CountOpenAsync()
    {
        lock (_lock)
        {
            if (_count is null or { IsCompleted: true })
            {
                _count = KeptFailures.CountOpenAsync(database, settings, CancellationToken.None);
            }

            return _count;
        }
    }
}
