using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;
using Redeliver.Failures;

namespace Redeliver.Audit;

/// <summary>Lets an Admin read the audit log. Nothing here changes it, and no other request changes a finished entry.</summary>
public static class AuditEndpoints
{
    private const int PageSize = 100;

    public static void MapAudit(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/audit", ReadPageAsync).RequireRole(Role.Admin);

    /// <summary>Returns the newest entries that match, or the newest that are older than the one with the given ID.</summary>
    private static async Task<AuditPage> ReadPageAsync(
        long? before,
        [AsParameters] AuditFilter filter,
        UsableDatabase database,
        AuditSettings settings,
        FailureSettings failureSettings,
        CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        // They are deleted only every so often.
        var oldest = DateTimeOffset.UtcNow - settings.Retention;
        var entries = filter.Apply(context.AuditEntries.Where(entry => entry.At > oldest), context.Users);
        if (before is not null)
        {
            // Null if it has been deleted. Then the older ones have been too, and the query finds nothing.
            var last = await context.AuditEntries.Where(entry => entry.Id == before)
                .Select(entry => (DateTimeOffset?)entry.At)
                .SingleOrDefaultAsync(cancellationToken);
            entries = entries.Where(entry => entry.At < last || (entry.At == last && entry.Id < before));
        }

        var failures = KeptFailures.In(context, failureSettings);
        // One more than a page, to know whether there are older ones.
        var found = await entries
            .OrderByDescending(entry => entry.At).ThenByDescending(entry => entry.Id)
            .Take(PageSize + 1)
            .Select(entry => new ListedEntry(
                entry.Id,
                entry.At,
                entry.Action,
                context.Users.Any(user => user.NormalisedUsername == entry.NormalisedUsername) ? entry.Username : null,
                context.Users.Any(user => user.NormalisedUsername == entry.NormalisedUsername && user.Subject != null),
                entry.AffectedUsername,
                entry.FailureId,
                failures.Any(failure => failure.Id == entry.FailureId),
                entry.BulkReplayId,
                context.BulkReplays.Any(job => job.Id == entry.BulkReplayId),
                entry.OriginalStream,
                entry.OriginalSequence,
                entry.Subject,
                entry.Result,
                entry.Detail))
            .ToListAsync(cancellationToken);
        return new AuditPage(found.Take(PageSize), found.Count > PageSize);
    }
}

public sealed record AuditPage(IEnumerable<ListedEntry> Entries, bool HasOlder);

/// <summary>
/// The username is null if no user has it, because people sometimes type their password or a setup code in its place.
/// </summary>
public sealed record ListedEntry(
    long Id,
    DateTimeOffset At,
    AuditAction Action,
    string? Username,
    bool UsesSingleSignOn,
    string? AffectedUsername,
    long? FailureId,
    bool IsFailureKept,
    long? BulkReplayId,
    bool IsBulkReplayKept,
    string? OriginalStream,
    long? OriginalSequence,
    string? Subject,
    AuditResult Result,
    string? Detail);
