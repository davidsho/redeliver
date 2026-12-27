using Microsoft.EntityFrameworkCore;

using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Redeliver.Failures;

/// <summary>
/// Saves each failure NATS announces, with a copy of its message. An announcement is acknowledged only after it is
/// saved, so if Redeliver stops in between, NATS sends it again, and its ID shows that it was saved already.
/// </summary>
public sealed partial class FailureCapture(
    PendingAnnouncements announcements,
    OriginalMessages originals,
    UsableDatabase database,
    ConnectionCheck natsCheck,
    DatabaseCheck databaseCheck,
    CapturedFailures captured,
    ILogger<FailureCapture> logger) : BackgroundService
{
    private const int BatchSize = 100;

    private static readonly TimeSpan TimeBetweenTries = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long to wait for announcements before checking again that everything capture needs is there. Announcements
    /// arrive at once, not at the end.
    /// </summary>
    private static readonly TimeSpan TimeToWait = TimeSpan.FromSeconds(2);

    private readonly LatestProblem _latestProblem = new();

    private volatile CaptureStatus _status = new(CaptureState.Starting);

    public CaptureStatus Status => _status;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var period = natsCheck.Period;
            Exception? problem;
            try
            {
                problem = await CaptureBatchAsync(stoppingToken);
            }
            catch (Exception caught) when (IsExpected(caught) && !stoppingToken.IsCancellationRequested)
            {
                problem = caught;
            }

            SetStatus(problem);
            if (problem is not null)
            {
                // Also gives a server that is stopping the time to stop, because it can still answer the checks. That is
                // why it waits after a single message that couldn't be read too, at most once for each batch.
                await Task.Delay(TimeBetweenTries, stoppingToken);
            }

            await LogIfNewAsync(problem, period, stoppingToken);
        }
    }

    private static bool IsExpected(Exception problem) =>
        problem is BlockedByStreamException or RefusedException || JetStreamErrors.IsFromNats(problem)
        || DatabaseCheck.IsFromPostgres(problem);

    /// <summary>Returns what went wrong if a message couldn't be read.</summary>
    private async Task<Exception?> CaptureBatchAsync(CancellationToken cancellationToken)
    {
        var consumer = await announcements.PrepareAsync(cancellationToken);
        await using var context = await database.OpenAsync(cancellationToken);
        Exception? problem = null;
        var batch = consumer.FetchAsync<byte[]>(
            new NatsJSFetchOpts { MaxMsgs = BatchSize, Expires = TimeToWait }, cancellationToken: cancellationToken);
        await foreach (var message in batch)
        {
            problem = await TryCaptureAsync(context, message, cancellationToken) ?? problem;
        }

        return problem;
    }

    /// <summary>
    /// Returns what went wrong if the message couldn't be read. NATS then sends the announcement again shortly, so that
    /// one stream that doesn't answer can't hold up failures in the others.
    /// </summary>
    private async Task<Exception?> TryCaptureAsync(
        RedeliverDbContext context, INatsJSMsg<byte[]> message, CancellationToken cancellationToken)
    {
        Exception? problem = null;
        try
        {
            var announcement = FailureAnnouncement.Parse(message.Data);
            if (announcement is null)
            {
                LogNotUnderstood(message.Subject);
            }
            else
            {
                await SaveOnceAsync(context, announcement, cancellationToken);
            }

            await message.AckAsync(cancellationToken: cancellationToken);
        }
        catch (Exception caught) when (JetStreamErrors.IsFromNats(caught) && !cancellationToken.IsCancellationRequested)
        {
            problem = caught;
            await message.NakAsync(new AckOpts { NakDelay = TimeBetweenTries }, cancellationToken);
        }

        return problem;
    }

    private async Task SaveOnceAsync(
        RedeliverDbContext context, FailureAnnouncement announcement, CancellationToken cancellationToken)
    {
        if (!await context.Failures.AnyAsync(failure => failure.AnnouncementId == announcement.Id, cancellationToken))
        {
            var original = await originals.FindAsync(announcement, cancellationToken);
            context.Add(CreateFailure(announcement, original));
            await context.SaveChangesAsync(cancellationToken);
            captured.Add(announcement.Stream, announcement.Consumer);
            // Otherwise the context keeps every message of the batch in memory.
            context.ChangeTracker.Clear();
        }
    }

    private static Failure CreateFailure(FailureAnnouncement announcement, StoredMessage? original) => new()
    {
        AnnouncementId = announcement.Id,
        Kind = announcement.Kind,
        Stream = announcement.Stream,
        Consumer = announcement.Consumer,
        Sequence = announcement.Sequence,
        Deliveries = announcement.Deliveries,
        Reason = WithoutNulls(announcement.Reason),
        AnnouncedAt = announcement.Timestamp.ToUniversalTime(),
        Subject = WithoutNulls(original?.Subject),
        Headers = string.IsNullOrEmpty(original?.Hdrs) ? null : Convert.FromBase64String(original.Hdrs),
        Body = original?.Data.ToArray()
    };

    /// <summary>PostgreSQL can't store this character in text, and a service can put it in a reason.</summary>
    private static string? WithoutNulls(string? text) => text?.Replace('\0', '\uFFFD');

    private void SetStatus(Exception? problem) =>
        _status = problem switch
        {
            null => new CaptureStatus(CaptureState.Running),
            BlockedByStreamException blocked => new CaptureStatus(CaptureState.BlockedByStream, blocked.Stream),
            _ => new CaptureStatus(CaptureState.NotRunning)
        };

    private async Task LogIfNewAsync(Exception? problem, int period, CancellationToken cancellationToken)
    {
        var isWorthLogging = problem is not null && !await IsLoggedByCheckAsync(problem, period, cancellationToken);
        if (_latestProblem.IsNew(isWorthLogging ? problem!.Message : null))
        {
            LogProblem(problem!);
        }
    }

    /// <summary>The checks log why NATS doesn't answer or the database can't be used.</summary>
    private async Task<bool> IsLoggedByCheckAsync(Exception problem, int period, CancellationToken cancellationToken) =>
        problem is RefusedException
        || !await natsCheck.IsStillInAsync(period, cancellationToken)
        || (DatabaseCheck.IsFromPostgres(problem)
            && (await databaseCheck.RunAsync(cancellationToken)).State == DatabaseState.NotAvailable);

    [LoggerMessage(LogLevel.Warning, "Redeliver can't capture failures at the moment, and keeps trying")]
    private partial void LogProblem(Exception problem);

    [LoggerMessage(LogLevel.Warning, "Ignored a message on {Subject} that isn't a failure announcement from NATS")]
    private partial void LogNotUnderstood(string subject);
}
