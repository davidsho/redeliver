using System.Linq.Expressions;
using System.Net.Mime;
using System.Security.Claims;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;
using Redeliver.Receivers;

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
        failure.Status,
        failure.Version);

    private static readonly Func<Failure, ListedFailure> ToListed = Listed.Compile();

    public static void MapFailures(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/failures", ReadPageAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/failures/changes", ReadChangesAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/failures/counts", CountOpenAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/failures/{id:long}", OpenAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/failures/{id:long}/body", DownloadBodyAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/failures/{id:long}/receivers", FindReceiversAsync).RequireRole(Role.Viewer);
        app.MapPost(
            "/api/failures/{id:long}/replay",
            (long id, ReplayRequest request, ClaimsPrincipal user, Replays replays, CancellationToken cancellationToken) =>
                replays.ReplayAsync(id, request.Version, user.Identity!.Name!, cancellationToken))
            .RequireRole(Role.Operator);
        app.MapPost("/api/failures/{id:long}/discard", async (
            long id, DiscardRequest request, ClaimsPrincipal user, Discards discards, CancellationToken cancellationToken) =>
        {
            await discards.DiscardAsync(id, request.Version, request.Reason, user.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Operator);
        app.MapPost("/api/failures/{id:long}/reopen", async (
            long id, ReopenRequest request, ClaimsPrincipal user, Discards discards, CancellationToken cancellationToken) =>
        {
            await discards.ReopenAsync(id, request.Version, user.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Operator);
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
        // Read first, and nothing newer is listed, so that a failure saved meanwhile counts as new and isn't missed.
        // Capture saves one failure at a time, so none with a lower ID can appear later.
        var lastId = await context.Failures.MaxAsync(failure => (long?)failure.Id, cancellationToken) ?? 0;
        var matching = filter.Apply(KeptFailures.In(context, settings)).Where(failure => failure.Id <= lastId);
        var older = matching;
        if (before is not null)
        {
            // Null if it has been deleted. Then the older ones have been too, and the query finds nothing.
            var last = await context.Failures.Where(failure => failure.Id == before)
                .Select(failure => (DateTimeOffset?)failure.AnnouncedAt)
                .SingleOrDefaultAsync(cancellationToken);
            older = older.Where(
                failure => failure.AnnouncedAt < last || (failure.AnnouncedAt == last && failure.Id < before));
        }

        // One more than a page, to know whether there are older ones. Leaves out the headers and bodies.
        var found = await older
            .OrderByDescending(failure => failure.AnnouncedAt).ThenByDescending(failure => failure.Id)
            .Take(PageSize + 1)
            .Select(Listed)
            .ToListAsync(cancellationToken);
        return new FailurePage(
            capture.Status,
            found.Take(PageSize),
            found.Count > PageSize,
            await matching.CountAsync(cancellationToken),
            lastId);
    }

    /// <summary>Returns how many failures match, and how many of those were saved after the one with the given ID.</summary>
    private static async Task<FailureChanges> ReadChangesAsync(
        long after,
        [AsParameters] FailureFilter filter,
        UsableDatabase database,
        FailureCapture capture,
        FailureSettings settings,
        CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        // One query for both, because every open page asks this every few seconds.
        var counts = await filter.Apply(KeptFailures.In(context, settings))
            .GroupBy(_ => 1)
            .Select(all => new { All = all.Count(), New = all.Count(failure => failure.Id > after) })
            .SingleOrDefaultAsync(cancellationToken);
        return new FailureChanges(capture.Status, counts?.All ?? 0, counts?.New ?? 0);
    }

    /// <summary>Returns how many open failures each consumer has, leaving out those that have none.</summary>
    private static async Task<List<ConsumerFailures>> CountOpenAsync(
        UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        return await KeptFailures.In(context, settings)
            .Where(failure => failure.Status == FailureStatus.Open)
            .GroupBy(failure => new { failure.Stream, failure.Consumer })
            .Select(open => new ConsumerFailures(open.Key.Stream, open.Key.Consumer, open.Count()))
            .ToListAsync(cancellationToken);
    }

    private static async Task<OpenedFailure> OpenAsync(
        long id, UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        var failure = await KeptFailures.FindAsync(id, database, settings, cancellationToken);
        return new OpenedFailure(
            ToListed(failure),
            failure.Subject is null ? null : MessageContent.From(failure.Headers, failure.Body));
    }

    /// <summary>Always a file to save, because a browser would run a body that holds HTML or script.</summary>
    private static async Task<FileContentHttpResult> DownloadBodyAsync(
        long id, UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        var failure = await KeptFailures.FindAsync(id, database, settings, cancellationToken);
        return failure.Subject is null
            ? throw KeptFailures.MessageNotAvailable()
            : TypedResults.File(failure.Body ?? [], MediaTypeNames.Application.Octet, $"failure-{id}-body");
    }

    /// <summary>Returns who would receive the message if it were sent again, as the streams are now.</summary>
    private static async Task<IReadOnlyList<Receiver>> FindReceiversAsync(
        long id,
        UsableDatabase database,
        FailureSettings settings,
        ReceiverFinder receivers,
        CancellationToken cancellationToken)
    {
        var failure = await KeptFailures.FindAsync(id, database, settings, cancellationToken);
        return await receivers.FindAsync(failure.Subject ?? throw KeptFailures.MessageNotAvailable(), cancellationToken);
    }
}

/// <summary>
/// Count is how many match on all pages. LastId is the last failure saved before this was read, whether or not it
/// matches. A late failure can be older than those listed, but its ID is always higher.
/// </summary>
public sealed record FailurePage(
    CaptureStatus Capture, IEnumerable<ListedFailure> Failures, bool HasOlder, int Count, long LastId);

public sealed record FailureChanges(CaptureStatus Capture, int Count, int New);

/// <summary>Two streams can each have a consumer of the same name, so the stream is part of which consumer it is.</summary>
public sealed record ConsumerFailures(string Stream, string Consumer, int Count);

/// <summary>
/// A failure without its message. The subject is null if the message is no longer available. Whoever changes the failure
/// sends back the version, to show what they saw.
/// </summary>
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
    FailureStatus Status,
    int Version);

/// <summary>The message is null if it is no longer available.</summary>
public sealed record OpenedFailure(ListedFailure Failure, MessageContent? Message);
