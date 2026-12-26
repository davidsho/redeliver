namespace Redeliver;

/// <summary>
/// Checks NATS every few seconds, so that the log says when it is lost and when it returns even if nobody has the page
/// open. <see cref="DatabasePreparation"/> does the same for the database.
/// </summary>
public sealed class ConnectionWatch(ConnectionCheck check) : BackgroundService
{
    private static readonly TimeSpan TimeBetweenChecks = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeBetweenChecks);
        do
        {
            await check.RunAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
