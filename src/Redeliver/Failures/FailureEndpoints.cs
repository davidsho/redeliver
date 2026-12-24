using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;

namespace Redeliver.Failures;

public static class FailureEndpoints
{
    private const int PageSize = 100;

    public static void MapFailures(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/failures", ReadPageAsync).RequireRole(Role.Viewer);

    /// <summary>Returns the newest failures, or the newest that are older than the one with the given ID.</summary>
    private static async Task<FailurePage> ReadPageAsync(
        long? before,
        UsableDatabase database,
        FailureCapture capture,
        FailureSettings settings,
        CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        // Those past their time are deleted only every so often.
        var oldest = DateTimeOffset.UtcNow - settings.Retention;
        var failures = context.Failures.Where(failure => failure.AnnouncedAt > oldest);
        if (before is not null)
        {
            // Null if it has been deleted. Then the older ones have been too, and the query finds nothing.
            var last = await context.Failures.Where(failure => failure.Id == before)
                .Select(failure => (DateTimeOffset?)failure.AnnouncedAt)
                .SingleOrDefaultAsync(cancellationToken);
            failures = failures.Where(
                failure => failure.AnnouncedAt < last || (failure.AnnouncedAt == last && failure.Id < before));
        }

        // One more than a page, to know whether there are older ones. Leaves out the headers and bodies.
        var found = await failures
            .OrderByDescending(failure => failure.AnnouncedAt).ThenByDescending(failure => failure.Id)
            .Take(PageSize + 1)
            .Select(failure => new ListedFailure(
                failure.Id,
                failure.Kind,
                failure.Stream,
                failure.Consumer,
                failure.Sequence,
                failure.Deliveries,
                failure.Reason,
                failure.AnnouncedAt,
                failure.Subject,
                failure.Subject != null))
            .ToListAsync(cancellationToken);
        return new FailurePage(capture.Status, found.Take(PageSize), found.Count > PageSize);
    }
}

public sealed record FailurePage(CaptureStatus Capture, IEnumerable<ListedFailure> Failures, bool HasOlder);

/// <summary>A failure without its message. The subject is null if the message is no longer available.</summary>
public sealed record ListedFailure(
    long Id,
    FailureKind Kind,
    string Stream,
    string Consumer,
    long Sequence,
    long Deliveries,
    string? Reason,
    DateTimeOffset AnnouncedAt,
    string? Subject,
    bool IsMessageAvailable);
