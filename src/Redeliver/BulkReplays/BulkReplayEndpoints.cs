using System.Security.Claims;

using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;
using Redeliver.Failures;

namespace Redeliver.BulkReplays;

/// <summary>What chooses the failures is in the address, as it is for the list of failures.</summary>
public static class BulkReplayEndpoints
{
    private const int PageSize = 100;

    public static void MapBulkReplays(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/bulk-replays", ListAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/bulk-replays/{id:long}", OpenAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/bulk-replays/preview", (
            [AsParameters] FailureFilter filter, BulkReplayManagement jobs, CancellationToken cancellationToken) =>
            jobs.PreviewAsync(filter, cancellationToken)).RequireRole(Role.Operator);
        app.MapPost("/api/bulk-replays", async (
            [AsParameters] FailureFilter filter,
            StartBulkReplayRequest request,
            ClaimsPrincipal user,
            BulkReplayManagement jobs,
            CancellationToken cancellationToken) =>
            new StartedBulkReplay(await jobs.StartAsync(filter, request, user.Identity!.Name!, cancellationToken)))
            .RequireRole(Role.Operator);
        app.MapPost("/api/bulk-replays/{id:long}/cancel", async (
            long id, ClaimsPrincipal user, BulkReplayManagement jobs, CancellationToken cancellationToken) =>
        {
            await jobs.CancelAsync(id, user.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Operator);
        app.MapPost("/api/bulk-replays/{id:long}/resume", async (
            long id, ClaimsPrincipal user, BulkReplayManagement jobs, CancellationToken cancellationToken) =>
        {
            await jobs.ResumeAsync(id, user.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Operator);
    }

    /// <summary>Returns the newest, or the newest that are older than the one with the given ID.</summary>
    private static async Task<BulkReplayPage> ListAsync(
        long? before, UsableDatabase database, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        // One more than a page, to know whether there are older ones.
        var found = await context.BulkReplays
            .Where(job => before == null || job.Id < before)
            .OrderByDescending(job => job.Id)
            .Take(PageSize + 1)
            .Select(job => new ListedBulkReplay(job.Id, job.Username, job.StartedAt, job.State, job.Total))
            .ToListAsync(cancellationToken);
        return new BulkReplayPage(found.Take(PageSize), found.Count > PageSize);
    }

    /// <summary>
    /// Returns how far the job is, and the first of its failures that need a look, or the first that come after the one
    /// at this position.
    /// </summary>
    private static async Task<OpenedBulkReplay> OpenAsync(
        long id, int? after, UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        var job = await context.BulkReplays.AsNoTracking().SingleOrDefaultAsync(found => found.Id == id, cancellationToken)
            ?? throw BulkReplayManagement.NotFound();
        var items = context.BulkReplayItems.Where(item => item.BulkReplayId == id);
        var counts = await items.GroupBy(item => item.Outcome)
            .Select(same => new { same.Key, Count = same.Count() })
            .ToDictionaryAsync(same => same.Key, same => same.Count, cancellationToken);
        var failures = KeptFailures.In(context, settings);
        // One more than a page, to know whether there are more.
        var found = await items
            .Where(item => item.Position > (after ?? 0)
                && item.Outcome != BulkReplayOutcome.Waiting
                && (item.Outcome != BulkReplayOutcome.Sent || item.Detail != null))
            .OrderBy(item => item.Position)
            .Take(PageSize + 1)
            .Select(item => new ListedItem(
                item.Position,
                item.FailureId,
                failures.Any(failure => failure.Id == item.FailureId),
                failures.Where(failure => failure.Id == item.FailureId).Select(failure => failure.Subject).FirstOrDefault(),
                item.Outcome,
                item.Detail))
            .ToListAsync(cancellationToken);
        return new OpenedBulkReplay(
            job.Id,
            job.Username,
            job.StartedAt,
            job.ResumedBy,
            job.ResumedAt,
            job.EndedAt,
            job.Rate,
            new ChosenFailures(job.Stream, job.Consumer, job.Subject, job.From, job.Until),
            job.State,
            job.Problem,
            job.Total,
            counts.GetValueOrDefault(BulkReplayOutcome.Sent),
            counts.GetValueOrDefault(BulkReplayOutcome.Failed),
            counts.GetValueOrDefault(BulkReplayOutcome.Skipped),
            counts.GetValueOrDefault(BulkReplayOutcome.Waiting),
            found.Take(PageSize),
            found.Count > PageSize);
    }
}

public sealed record StartedBulkReplay(long Id);

public sealed record BulkReplayPage(IEnumerable<ListedBulkReplay> BulkReplays, bool HasOlder);

public sealed record ListedBulkReplay(
    long Id, string Username, DateTimeOffset StartedAt, BulkReplayState State, int Total);

/// <summary>Items holds only those that weren't confirmed, or that someone has to know something about.</summary>
public sealed record OpenedBulkReplay(
    long Id,
    string Username,
    DateTimeOffset StartedAt,
    string? ResumedBy,
    DateTimeOffset? ResumedAt,
    DateTimeOffset? EndedAt,
    int Rate,
    ChosenFailures Filter,
    BulkReplayState State,
    string? Problem,
    int Total,
    int Sent,
    int Failed,
    int Skipped,
    int Remaining,
    IEnumerable<ListedItem> Items,
    bool HasMore);

/// <summary>What the failures were filtered by. Null for anything they weren't.</summary>
public sealed record ChosenFailures(
    string? Stream, string? Consumer, string? Subject, DateTimeOffset? From, DateTimeOffset? Until);

/// <summary>The subject is null once the failure has been deleted.</summary>
public sealed record ListedItem(
    int Position, long FailureId, bool IsFailureKept, string? Subject, BulkReplayOutcome Outcome, string? Detail);
