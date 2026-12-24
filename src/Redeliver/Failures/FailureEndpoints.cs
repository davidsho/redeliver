using System.Linq.Expressions;
using System.Net.Mime;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;

namespace Redeliver.Failures;

public static class FailureEndpoints
{
    private const int PageSize = 100;

    private static readonly Expression<Func<Failure, ListedFailure>> Listed = failure => new ListedFailure(
        failure.Id,
        failure.Kind,
        failure.Stream,
        failure.Consumer,
        failure.Sequence,
        failure.Deliveries,
        failure.Reason,
        failure.AnnouncedAt,
        failure.Subject,
        failure.Subject != null,
        failure.Status);

    private static readonly Func<Failure, ListedFailure> ToListed = Listed.Compile();

    public static void MapFailures(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/failures", ReadPageAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/failures/{id:long}", OpenAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/failures/{id:long}/body", DownloadBodyAsync).RequireRole(Role.Viewer);
        // The page's own address for a failure, for anyone, because the page holds the sign-in form.
        app.MapFallbackToFile("/failures/{id:long}", "index.html").AllowAnonymous();
    }

    /// <summary>Returns the newest failures that match, or the newest that are older than the one with the given ID.</summary>
    private static async Task<FailurePage> ReadPageAsync(
        long? before,
        [AsParameters] FailureFilter filter,
        UsableDatabase database,
        FailureCapture capture,
        FailureSettings settings,
        CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        var failures = filter.Apply(KeptIn(context, settings));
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
            .Select(Listed)
            .ToListAsync(cancellationToken);
        return new FailurePage(capture.Status, found.Take(PageSize), found.Count > PageSize);
    }

    private static async Task<OpenedFailure> OpenAsync(
        long id, UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        var failure = await FindAsync(id, database, settings, cancellationToken);
        return new OpenedFailure(
            ToListed(failure),
            failure.Subject is null ? null : MessageContent.From(failure.Headers, failure.Body));
    }

    /// <summary>Always a file to save, because a browser would run a body that holds HTML or script.</summary>
    private static async Task<FileContentHttpResult> DownloadBodyAsync(
        long id, UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        var failure = await FindAsync(id, database, settings, cancellationToken);
        return failure.Subject is null
            ? throw new RefusedException(StatusCodes.Status404NotFound, "The message is no longer available.")
            : TypedResults.File(failure.Body ?? [], MediaTypeNames.Application.Octet, $"failure-{id}-body");
    }

    private static async Task<Failure> FindAsync(
        long id, UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        return await KeptIn(context, settings).AsNoTracking()
                .SingleOrDefaultAsync(failure => failure.Id == id, cancellationToken)
            ?? throw new RefusedException(
                StatusCodes.Status404NotFound,
                $"There is no such failure. Failures are deleted after {settings.Retention.TotalDays} days.");
    }

    /// <summary>Leaves out those past their time, which are deleted only every so often.</summary>
    private static IQueryable<Failure> KeptIn(RedeliverDbContext context, FailureSettings settings)
    {
        var oldest = DateTimeOffset.UtcNow - settings.Retention;
        return context.Failures.Where(failure => failure.AnnouncedAt > oldest);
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
    bool IsMessageAvailable,
    FailureStatus Status);

/// <summary>The message is null if it is no longer available.</summary>
public sealed record OpenedFailure(ListedFailure Failure, MessageContent? Message);
