using Microsoft.EntityFrameworkCore;

namespace Redeliver.Failures;

/// <summary>Deletes failures, and their copies of messages, once they have been kept for long enough.</summary>
public sealed class FailureExpiry(UsableDatabase database, FailureSettings settings) : BackgroundService
{
    private static readonly TimeSpan TimeBetweenChecks = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeBetweenChecks);
        do
        {
            await DeleteOldAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task DeleteOldAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var context = await database.OpenAsync(cancellationToken);
            var oldest = DateTimeOffset.UtcNow - settings.Retention;
            await context.Failures.Where(failure => failure.AnnouncedAt <= oldest).ExecuteDeleteAsync(cancellationToken);
        }
        catch (Exception problem) when (problem is RefusedException || DatabaseCheck.IsFromPostgres(problem))
        {
            // DatabaseCheck logs why, and this tries again.
        }
    }
}
