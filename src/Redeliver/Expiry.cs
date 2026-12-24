using Microsoft.EntityFrameworkCore;

using Redeliver.Audit;
using Redeliver.Failures;

namespace Redeliver;

/// <summary>
/// Deletes failures, with their copies of messages, and audit entries, each once they have been kept for long enough.
/// </summary>
public sealed class Expiry(UsableDatabase database, FailureSettings failures, AuditSettings audit) : BackgroundService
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
            var oldestFailure = DateTimeOffset.UtcNow - failures.Retention;
            await context.Failures.Where(failure => failure.AnnouncedAt <= oldestFailure).ExecuteDeleteAsync(cancellationToken);
            var oldestEntry = DateTimeOffset.UtcNow - audit.Retention;
            await context.AuditEntries.Where(entry => entry.At <= oldestEntry).ExecuteDeleteAsync(cancellationToken);
        }
        catch (Exception problem) when (problem is RefusedException || DatabaseCheck.IsFromPostgres(problem))
        {
            // DatabaseCheck logs why, and this tries again.
        }
    }
}
