using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;

namespace Redeliver.Failures;

/// <summary>Discards failures that don't need fixing, and reopens them. Neither touches the original message.</summary>
public sealed class Discards(UsableDatabase database, FailureSettings settings, RecordedSends sends)
{
    private const int LongestReason = 500;

    public Task DiscardAsync(
        long id, int version, string? reason, string username, CancellationToken cancellationToken)
    {
        var given = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        ValidateReason(given);
        var entry = Describe(AuditAction.Discard, id, username, given);
        return ChangeAsync(id, version, FailureStatus.Open, FailureStatus.Discarded, entry, cancellationToken);
    }

    public Task ReopenAsync(long id, int version, string username, CancellationToken cancellationToken)
    {
        var entry = Describe(AuditAction.Reopen, id, username);
        return ChangeAsync(id, version, FailureStatus.Discarded, FailureStatus.Open, entry, cancellationToken);
    }

    /// <summary>
    /// Saves the change and its audit entry together, so neither exists without the other. The entry can therefore say
    /// at once that it succeeded.
    /// </summary>
    private async Task ChangeAsync(
        long id, int version, FailureStatus from, FailureStatus to, AuditEntry entry, CancellationToken cancellationToken)
    {
        // Only to refuse a failure that doesn't exist or is past its time.
        await KeptFailures.FindAsync(id, database, settings, cancellationToken);
        // Whoever opened the failure while it is being sent saw its new version, but the result of sending it would still
        // overwrite this change. Someone with an older version is refused below.
        if (sends.IsSending(id))
        {
            throw ChangedMeanwhile();
        }

        await using var context = await database.OpenAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var changed = await context.Failures
            .Where(failure => failure.Id == id && failure.Version == version && failure.Status == from)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(failure => failure.Status, to)
                    .SetProperty(failure => failure.Version, failure => failure.Version + 1),
                cancellationToken);
        if (changed == 0)
        {
            throw ChangedMeanwhile();
        }

        context.Add(entry);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static AuditEntry Describe(AuditAction action, long id, string username, string? reason = null) =>
        new()
        {
            Action = action,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            FailureId = id,
            Result = AuditResult.Succeeded,
            Detail = reason
        };

    private static void ValidateReason(string? reason)
    {
        if (reason is not null && (reason.Length > LongestReason || reason.Contains('\0')))
        {
            throw new RefusedException(
                StatusCodes.Status400BadRequest, $"Enter a reason of up to {LongestReason} characters.");
        }
    }

    private static RefusedException ChangedMeanwhile() =>
        new(
            StatusCodes.Status409Conflict,
            "Someone has replayed or changed this failure since you opened it. Your change was not saved.");
}

/// <summary>Version is that of the failure the user saw.</summary>
public sealed record DiscardRequest(int Version, string? Reason = null);

/// <summary>Version is that of the failure the user saw.</summary>
public sealed record ReopenRequest(int Version);
