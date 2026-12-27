using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;
using Redeliver.Audit;
using Redeliver.BulkReplays;
using Redeliver.Failures;
using Redeliver.SingleSignOn;

namespace Redeliver;

/// <summary>
/// Deletes failures, with their copies of messages, bulk replays and audit entries, each once they have been kept for long
/// enough. Bulk replays are kept for as long as failures. Also deletes the sessions that single sign-on has ended.
/// </summary>
public sealed class Expiry(
    UsableDatabase database, FailureSettings failures, AuditSettings audit, SingleSignOnSettings singleSignOn)
    : BackgroundService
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
            await Sessions.DeleteNotAllowedAsync(context, singleSignOn, cancellationToken);
            var oldestFailure = DateTimeOffset.UtcNow - failures.Retention;
            await context.Failures.Where(failure => failure.AnnouncedAt <= oldestFailure).ExecuteDeleteAsync(cancellationToken);
            await context.BulkReplays
                .Where(job => job.StartedAt <= oldestFailure && job.State != BulkReplayState.Running)
                .ExecuteDeleteAsync(cancellationToken);
            var oldestEntry = DateTimeOffset.UtcNow - audit.Retention;
            await context.AuditEntries.Where(entry => entry.At <= oldestEntry).ExecuteDeleteAsync(cancellationToken);
        }
        catch (Exception problem) when (problem is RefusedException || DatabaseCheck.IsFromPostgres(problem))
        {
            // DatabaseCheck logs why, and this tries again.
        }
    }
}
