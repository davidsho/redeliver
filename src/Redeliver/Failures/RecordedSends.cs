using System.Collections.Concurrent;

using Microsoft.EntityFrameworkCore;

namespace Redeliver.Failures;

/// <summary>
/// Sends messages, each recorded in the audit log before and after. One that is sent for a failure raises the failure's
/// version, so a second request that was based on the same version is refused.
/// </summary>
public sealed partial class RecordedSends(UsableDatabase database, ILogger<RecordedSends> logger)
{
    /// <summary>
    /// Failures whose message is being sent now. Someone who opens the failure meanwhile sees its new version, but not
    /// yet the result. Only one copy of Redeliver runs, so this doesn't have to be in the database.
    /// </summary>
    private readonly ConcurrentDictionary<long, bool> _sending = [];

    public bool IsSending(long failureId) => _sending.ContainsKey(failureId);

    /// <summary>
    /// Sends a message for the attempt's failure, if nobody has changed the failure since it had this version. The
    /// failure becomes replayed once the message is stored.
    /// </summary>
    public async Task<SendResult> SendForFailureAsync(
        AuditEntry attempt, int version, Func<Task<StoredPlace?>> send, CancellationToken cancellationToken)
    {
        var id = attempt.FailureId!.Value;
        if (!_sending.TryAdd(id, true))
        {
            throw ChangedMeanwhile();
        }

        try
        {
            await using var context = await database.OpenAsync(cancellationToken);
            await RecordAttemptAsync(context, attempt, version, cancellationToken);
            return await SendAsync(context, attempt, send);
        }
        finally
        {
            _sending.TryRemove(id, out _);
        }
    }

    /// <summary>Sends a message that isn't for a failure.</summary>
    public async Task<SendResult> SendAsync(
        AuditEntry attempt, Func<Task<StoredPlace?>> send, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        context.Add(attempt);
        await context.SaveChangesAsync(cancellationToken);
        return await SendAsync(context, attempt, send);
    }

    /// <summary>Saves the attempt and the new version together, so neither a lost nor a repeated one is ever sent.</summary>
    private static async Task RecordAttemptAsync(
        RedeliverDbContext context, AuditEntry attempt, int version, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await context.Failures
            .Where(found => found.Id == attempt.FailureId && found.Version == version)
            .ExecuteUpdateAsync(set => set.SetProperty(found => found.Version, found => found.Version + 1), cancellationToken);
        if (claimed == 0)
        {
            throw ChangedMeanwhile();
        }

        context.Add(attempt);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static RefusedException ChangedMeanwhile() =>
        new(
            StatusCodes.Status409Conflict,
            "Someone has replayed or changed this failure since you opened it. Nothing was sent this time.");

    private async Task<SendResult> SendAsync(
        RedeliverDbContext context, AuditEntry attempt, Func<Task<StoredPlace?>> send)
    {
        try
        {
            var stored = await send();
            attempt.Result = stored is null ? AuditResult.Sent : AuditResult.Succeeded;
            attempt.Detail = stored is null
                ? "Somebody was listening, but nothing confirms that the message was processed"
                : $"Stored in {stored.Stream} at sequence {stored.Sequence}";
            return new SendResult(stored?.Stream, stored?.Sequence, await TrySaveResultAsync(context, attempt));
        }
        catch (SendProblemException problem)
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
            if (attempt.Result == AuditResult.Succeeded && attempt.FailureId is not null)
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
            LogNotSaved(problem, attempt.Id, attempt.Result, attempt.Detail);
        }

        return isSaved;
    }

    [LoggerMessage(LogLevel.Error, "Redeliver couldn't save the result of sending a message, audit entry {Id}: {Result}. {Detail}")]
    private partial void LogNotSaved(Exception problem, long id, AuditResult result, string? detail);
}

/// <summary>
/// Where JetStream stored the message. The stream and sequence are null if no stream stores its subject, and it was sent
/// to whoever was listening. IsRecorded is false if the database failed after that, so that neither the audit log nor
/// the failure shows it.
/// </summary>
public sealed record SendResult(string? Stream, long? Sequence, bool IsRecorded);
