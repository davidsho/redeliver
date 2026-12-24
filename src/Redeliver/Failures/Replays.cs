using System.Collections.Concurrent;

using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;

namespace Redeliver.Failures;

/// <summary>
/// Replays failures, each at most once for what its user saw. Every replay raises the failure's version, so a second
/// request that was based on the same version is refused.
/// </summary>
public sealed partial class Replays(
    UsableDatabase database, FailureSettings settings, ReplaySender sender, ILogger<Replays> logger)
{
    /// <summary>
    /// Those being sent now. Someone who opens the failure meanwhile sees its new version, but not yet the result. Only
    /// one copy of Redeliver runs, so this doesn't have to be in the database.
    /// </summary>
    private readonly ConcurrentDictionary<long, bool> _sending = [];

    public bool IsSending(long id) => _sending.ContainsKey(id);

    public async Task<ReplayResult> ReplayAsync(
        long id, int version, string username, CancellationToken cancellationToken)
    {
        var failure = await KeptFailures.FindAsync(id, database, settings, cancellationToken);
        var subject = failure.Subject ?? throw KeptFailures.MessageNotAvailable();
        if (!_sending.TryAdd(id, true))
        {
            throw ChangedMeanwhile();
        }

        try
        {
            await using var context = await database.OpenAsync(cancellationToken);
            var attempt = await RecordAttemptAsync(context, failure, version, username, cancellationToken);
            return await SendAsync(context, attempt, failure, subject);
        }
        finally
        {
            _sending.TryRemove(id, out _);
        }
    }

    /// <summary>Saves the attempt and the new version together, so neither a lost nor a repeated one is ever sent.</summary>
    private static async Task<AuditEntry> RecordAttemptAsync(
        RedeliverDbContext context, Failure failure, int version, string username, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await context.Failures
            .Where(found => found.Id == failure.Id && found.Version == version)
            .ExecuteUpdateAsync(set => set.SetProperty(found => found.Version, found => found.Version + 1), cancellationToken);
        if (claimed == 0)
        {
            throw ChangedMeanwhile();
        }

        var attempt = new AuditEntry
        {
            Action = AuditAction.Replay,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            FailureId = failure.Id,
            Subject = failure.Subject
        };
        context.Add(attempt);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return attempt;
    }

    private static RefusedException ChangedMeanwhile() =>
        new(
            StatusCodes.Status409Conflict,
            "Someone has replayed or changed this failure since you opened it. Nothing was sent this time.");

    private async Task<ReplayResult> SendAsync(
        RedeliverDbContext context, AuditEntry attempt, Failure failure, string subject)
    {
        try
        {
            var stored = await sender.SendAsync(subject, failure.Headers, failure.Body ?? []);
            attempt.Result = AuditResult.Succeeded;
            attempt.Detail = $"Stored in {stored.Stream} at sequence {stored.Sequence}";
            return new ReplayResult(stored.Stream, stored.Sequence, await TrySaveResultAsync(context, attempt));
        }
        catch (ReplayProblemException problem)
        {
            attempt.Result = problem.Result;
            attempt.Detail = problem.Message;
            await TrySaveResultAsync(context, attempt);
            throw;
        }
    }

    /// <summary>
    /// Returns whether it was saved. If not, the user must still learn what happened to the message, and the audit log
    /// shows the result as unknown.
    /// </summary>
    private async Task<bool> TrySaveResultAsync(RedeliverDbContext context, AuditEntry attempt)
    {
        var isSaved = false;
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            if (attempt.Result == AuditResult.Succeeded)
            {
                // The message has been sent, so this is true whatever else has changed. The version rises again for
                // anyone who opened the failure while it was being sent.
                await context.Failures.Where(found => found.Id == attempt.FailureId).ExecuteUpdateAsync(set => set
                    .SetProperty(found => found.Status, FailureStatus.Replayed)
                    .SetProperty(found => found.Version, found => found.Version + 1));
            }

            await context.SaveChangesAsync();
            await transaction.CommitAsync();
            isSaved = true;
        }
        catch (Exception problem) when (DatabaseCheck.IsFromPostgres(problem))
        {
            LogNotSaved(problem, attempt.FailureId, attempt.Result, attempt.Detail);
        }

        return isSaved;
    }

    [LoggerMessage(LogLevel.Error, "Redeliver couldn't save the result of replaying failure {Id}: {Result}. {Detail}")]
    private partial void LogNotSaved(Exception problem, long? id, AuditResult result, string? detail);
}

/// <summary>Version is that of the failure the user saw.</summary>
public sealed record ReplayRequest(int Version);

/// <summary>
/// Where JetStream stored the message. IsRecorded is false if the database failed after that, so that the failure
/// doesn't show it.
/// </summary>
public sealed record ReplayResult(string Stream, long Sequence, bool IsRecorded);
