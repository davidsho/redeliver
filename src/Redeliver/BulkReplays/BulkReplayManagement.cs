using System.Globalization;

using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;
using Redeliver.Failures;
using Redeliver.Receivers;

namespace Redeliver.BulkReplays;

/// <summary>
/// Shows what a bulk replay would do, and starts, cancels and resumes them. <see cref="BulkReplayRunner"/> does the sending.
/// </summary>
public sealed class BulkReplayManagement(
    UsableDatabase database, FailureSettings settings, ReceiverFinder receivers, BulkReplayRunner runner)
{
    private const int MostFailures = 10_000;
    private const int HighestRate = 50;

    /// <summary>Only one job may run, so those who start or resume one take turns.</summary>
    private const string Turn = "bulk-replays";

    public async Task<BulkReplayPreview> PreviewAsync(FailureFilter filter, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        // Read before the failures, so a change meanwhile counts as one that the user hasn't seen.
        var lastAuditId = await context.AuditEntries.MaxAsync(entry => (long?)entry.Id, cancellationToken) ?? 0;
        var lastId = await context.Failures.MaxAsync(failure => (long?)failure.Id, cancellationToken) ?? 0;
        var matching = FindOpen(context, filter, lastId);
        var sendable = matching.Where(failure => failure.Subject != null);
        var count = await sendable.CountAsync(cancellationToken);
        ValidateNotTooMany(count);

        var unavailable = await matching.CountAsync(failure => failure.Subject == null, cancellationToken);
        var maybeStored = await sendable.CountAsync(
            failure => context.AuditEntries.Any(
                entry => entry.FailureId == failure.Id
                    && (entry.Result == AuditResult.Unconfirmed || entry.Result == AuditResult.Unknown)),
            cancellationToken);
        var subjects = await sendable
            .GroupBy(failure => failure.Subject!)
            .Select(same => new { Subject = same.Key, Count = same.Count() })
            .OrderBy(same => same.Subject)
            .ToListAsync(cancellationToken);

        var allowed = subjects.Select(same => same.Subject).Where(subject => !MessageSender.IsReserved(subject)).ToList();
        var found = allowed.Count == 0
            ? new FoundReceivers([], [])
            : await receivers.FindForAllAsync(allowed, cancellationToken);
        var stored = allowed.Except(found.UnstoredSubjects).ToHashSet();
        var willFail = subjects.Where(same => !stored.Contains(same.Subject)).Sum(same => same.Count);
        return new BulkReplayPreview(count, unavailable, willFail, maybeStored, lastId, lastAuditId, found.Receivers);
    }

    /// <summary>Returns the job's ID. Saves the job together with its audit entry, so neither exists without the other.</summary>
    public async Task<long> StartAsync(
        FailureFilter filter, StartBulkReplayRequest request, string username, CancellationToken cancellationToken)
    {
        ValidateRate(request.Rate);

        await using var context = await database.OpenAsync(cancellationToken);
        await runner.WaitUntilReadyAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.WaitForTurnAsync(Turn, cancellationToken);
        await ValidateNoneRunsAsync(context, cancellationToken);
        var sendable = FindOpen(context, filter, request.LastId).Where(failure => failure.Subject != null);
        var chosen = await sendable
            .OrderBy(failure => failure.AnnouncedAt).ThenBy(failure => failure.Id)
            .Take(MostFailures + 1)
            .Select(failure => new { failure.Id, failure.Version })
            .ToListAsync(cancellationToken);
        ValidateNotTooMany(chosen.Count);
        ValidateAny(chosen.Count);
        await ValidateUnchangedAsync(context, sendable, request.LastAuditId, cancellationToken);

        var job = new BulkReplay
        {
            Username = username,
            Rate = request.Rate,
            Stream = NullIfEmpty(filter.Stream),
            Consumer = NullIfEmpty(filter.Consumer),
            Subject = NullIfEmpty(filter.Subject),
            From = filter.From?.ToUniversalTime(),
            Until = filter.Until?.ToUniversalTime(),
            Total = chosen.Count,
            Items =
            [
                .. chosen.Select((failure, index) => new BulkReplayItem
                {
                    Position = index + 1,
                    FailureId = failure.Id,
                    Version = failure.Version
                })
            ]
        };
        context.Add(job);
        await context.SaveChangesAsync(cancellationToken);
        context.Add(Describe(AuditAction.StartBulkReplay, job, username, job.Describe()));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return job.Id;
    }

    /// <summary>
    /// The runner reads the state before each message, so once this is saved it starts no other. One that it has already
    /// started is still counted. If it was interrupted, it had already ended then.
    /// </summary>
    public async Task CancelAsync(long id, string username, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        await runner.WaitUntilReadyAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var cancelled = await context.BulkReplays
            .Where(job => job.Id == id
                && (job.State == BulkReplayState.Running || job.State == BulkReplayState.Interrupted))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(job => job.State, BulkReplayState.Cancelled)
                    .SetProperty(job => job.EndedAt, job => job.EndedAt ?? DateTimeOffset.UtcNow),
                cancellationToken);
        var job = await context.BulkReplays.AsNoTracking().SingleOrDefaultAsync(found => found.Id == id, cancellationToken)
            ?? throw NotFound();
        ValidateCancelled(cancelled);

        context.Add(Describe(AuditAction.CancelBulkReplay, job, username, job.Describe()));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Lets the runner carry on with the items that still wait. Any that was tried has an outcome by now, because the
    /// runner settles what was on its way before a job becomes interrupted.
    /// </summary>
    public async Task ResumeAsync(long id, string username, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        await runner.WaitUntilReadyAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.WaitForTurnAsync(Turn, cancellationToken);
        await ValidateNoneRunsAsync(context, cancellationToken);
        var resumed = await context.BulkReplays
            .Where(job => job.Id == id && job.State == BulkReplayState.Interrupted)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(job => job.State, BulkReplayState.Running)
                    .SetProperty(job => job.Problem, (string?)null)
                    .SetProperty(job => job.EndedAt, (DateTimeOffset?)null)
                    .SetProperty(job => job.ResumedBy, username)
                    .SetProperty(job => job.ResumedAt, DateTimeOffset.UtcNow),
                cancellationToken);
        var job = await context.BulkReplays.AsNoTracking().SingleOrDefaultAsync(found => found.Id == id, cancellationToken)
            ?? throw NotFound();
        ValidateResumed(resumed);

        var remaining = await context.BulkReplayItems.CountAsync(
            item => item.BulkReplayId == id && item.Outcome == BulkReplayOutcome.Waiting, cancellationToken);
        var detail = string.Create(CultureInfo.InvariantCulture, $"{remaining:N0} left of {job.Describe()}");
        context.Add(Describe(AuditAction.ResumeBulkReplay, job, username, detail));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public static RefusedException NotFound() =>
        new(StatusCodes.Status404NotFound, "There is no such bulk replay. They are deleted after as long as failures are.");

    /// <summary>Leaves out those saved after the user looked.</summary>
    private IQueryable<Failure> FindOpen(RedeliverDbContext context, FailureFilter filter, long lastId)
    {
        ValidateOpen(filter.Status);
        return (filter with { Status = nameof(FailureStatus.Open) }).Apply(KeptFailures.In(context, settings))
            .Where(failure => failure.Id <= lastId);
    }

    private static AuditEntry Describe(AuditAction action, BulkReplay job, string username, string detail) =>
        new()
        {
            Action = action,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            BulkReplayId = job.Id,
            Result = AuditResult.Succeeded,
            Detail = detail
        };

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    private static void ValidateOpen(string? status)
    {
        if (!string.IsNullOrEmpty(status) && !status.Equals(nameof(FailureStatus.Open), StringComparison.OrdinalIgnoreCase))
        {
            throw new RefusedException(StatusCodes.Status400BadRequest, "Only open failures can be replayed together.");
        }
    }

    private static void ValidateRate(int rate)
    {
        if (rate is < 1 or > HighestRate)
        {
            throw new RefusedException(
                StatusCodes.Status400BadRequest, $"Choose a rate from 1 to {HighestRate} messages a second.");
        }
    }

    private static void ValidateNotTooMany(int count)
    {
        if (count > MostFailures)
        {
            var most = MostFailures.ToString("N0", CultureInfo.InvariantCulture);
            throw new RefusedException(
                StatusCodes.Status422UnprocessableEntity,
                $"More than {most} failures match, which is the most that can be replayed together. Narrow the filter, "
                + "such as to one consumer or a shorter time.");
        }
    }

    private static void ValidateAny(int count)
    {
        if (count == 0)
        {
            throw new RefusedException(
                StatusCodes.Status422UnprocessableEntity,
                "No open failure that matches has a message to send. Nothing was started.");
        }
    }

    /// <summary>
    /// One that was reopened since the user looked can match again, and one that was replayed may have been stored. The
    /// user hasn't agreed to send those. Every change to a failure is in the audit log. One that no longer matches isn't
    /// sent, so it doesn't matter.
    /// </summary>
    private static async Task ValidateUnchangedAsync(
        RedeliverDbContext context, IQueryable<Failure> sendable, long lastAuditId, CancellationToken cancellationToken)
    {
        var isChanged = await context.AuditEntries.AnyAsync(
            entry => entry.Id > lastAuditId && sendable.Any(failure => failure.Id == entry.FailureId), cancellationToken);
        if (isChanged)
        {
            throw new RefusedException(
                StatusCodes.Status412PreconditionFailed,
                "Someone has replayed or reopened a failure that matches since you looked, so nothing was started. Check "
                + "again what would be sent.");
        }
    }

    private static async Task ValidateNoneRunsAsync(RedeliverDbContext context, CancellationToken cancellationToken)
    {
        var running = await context.BulkReplays.AsNoTracking()
            .FirstOrDefaultAsync(job => job.State == BulkReplayState.Running, cancellationToken);
        if (running is not null)
        {
            throw new RefusedException(
                StatusCodes.Status409Conflict,
                $"{running.Sender} has {running.SenderAction} bulk replay {running.Id}, which is still running. Only one can run at a "
                + "time, so wait until it ends, or cancel it.");
        }
    }

    private static void ValidateCancelled(int cancelled)
    {
        if (cancelled == 0)
        {
            throw new RefusedException(StatusCodes.Status409Conflict, "This bulk replay has already ended.");
        }
    }

    private static void ValidateResumed(int resumed)
    {
        if (resumed == 0)
        {
            throw new RefusedException(
                StatusCodes.Status409Conflict,
                "This bulk replay was cancelled or has finished. Only an interrupted bulk replay can be resumed.");
        }
    }
}

/// <summary>
/// What a bulk replay would do. Count is how many it would send, of which WillFail have a subject that no stream stores
/// or that NATS uses itself, and MaybeStored were sent before without Redeliver learning whether they were stored.
/// Unavailable is how many more match, but have no message to send. LastId and LastAuditId are the last failure and
/// audit entry saved before this was read, whether or not they match.
/// </summary>
public sealed record BulkReplayPreview(
    int Count,
    int Unavailable,
    int WillFail,
    int MaybeStored,
    long LastId,
    long LastAuditId,
    IReadOnlyList<Receiver> Receivers);

/// <summary>LastId and LastAuditId are those of the preview that the user saw.</summary>
public sealed record StartBulkReplayRequest(int Rate, long LastId, long LastAuditId);
