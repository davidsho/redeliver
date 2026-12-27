using Microsoft.EntityFrameworkCore;

namespace Redeliver.Failures;

/// <summary>Reads failures, leaving out those past their time, which are deleted only every so often.</summary>
public static class KeptFailures
{
    public static IQueryable<Failure> In(RedeliverDbContext context, FailureSettings settings)
    {
        var oldest = DateTimeOffset.UtcNow - settings.Retention;
        return context.Failures.Where(failure => failure.AnnouncedAt > oldest);
    }

    public static async Task<Failure> FindAsync(
        long id, UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        return await In(context, settings).AsNoTracking()
                .SingleOrDefaultAsync(failure => failure.Id == id, cancellationToken)
            ?? throw new RefusedException(
                StatusCodes.Status404NotFound,
                $"There is no such failure. Failures are deleted after {settings.Retention.TotalDays} days.");
    }

    /// <summary>Returns how many open failures each consumer has, leaving out those that have none.</summary>
    public static async Task<List<ConsumerFailures>> CountOpenAsync(
        UsableDatabase database, FailureSettings settings, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        return await In(context, settings)
            .Where(failure => failure.Status == FailureStatus.Open)
            .GroupBy(failure => new { failure.Stream, failure.Consumer })
            .Select(open => new ConsumerFailures(open.Key.Stream, open.Key.Consumer, open.Count()))
            .ToListAsync(cancellationToken);
    }

    public static RefusedException MessageNotAvailable() =>
        new(StatusCodes.Status404NotFound, "The message is no longer available.");
}
