using System.Diagnostics;

using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;
using Redeliver.Failures;
using Redeliver.SingleSignOn;

namespace Redeliver.BulkReplays;

/// <summary>
/// Sends the messages of the running job in the background. It takes each step from the database, so a job doesn't
/// depend on the request that started it.
/// </summary>
public sealed partial class BulkReplayRunner(
    UsableDatabase database, Replays replays, SingleSignOnSettings singleSignOn, ILogger<BulkReplayRunner> logger)
    : BackgroundService
{
    private const int UnansweredAllowed = 5;

    private static readonly TimeSpan TimeBetweenChecks = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TimeToGetReady = TimeSpan.FromSeconds(5);

    /// <summary>Completes once no job from before the app started still looks as if it were running.</summary>
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Before this, a job in the database that looks as if it were running has in fact been interrupted. It takes a
    /// moment once the database can be used. Taking longer counts as a problem with the database.
    /// </summary>
    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        _ready.Task.WaitAsync(TimeToGetReady, cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeBetweenChecks);
        do
        {
            try
            {
                await RunNextAsync(stoppingToken);
            }
            catch (Exception problem) when (IsFromDatabase(problem))
            {
                // DatabaseCheck logs why, and this tries again.
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunNextAsync(CancellationToken stoppingToken)
    {
        await using var context = await database.OpenAsync(stoppingToken);
        var job = await context.BulkReplays.AsNoTracking()
            .SingleOrDefaultAsync(found => found.State == BulkReplayState.Running, stoppingToken);
        if (!_ready.Task.IsCompleted)
        {
            await SettleAsync(context, stoppingToken);
            if (job is not null)
            {
                await EndAsync(context, job.Id, "Redeliver stopped while this was running.", stoppingToken);
            }

            _ready.SetResult();
        }
        else if (job is not null)
        {
            await RunAsync(job, stoppingToken);
        }
    }

    private async Task RunAsync(BulkReplay job, CancellationToken stoppingToken)
    {
        string? problem = null;
        try
        {
            await SendAllAsync(job, stoppingToken);
        }
        catch (BulkReplayInterruptedException interruption)
        {
            problem = interruption.Message;
            LogInterrupted(job.Id, problem);
        }
        // Anything else would stop the whole app.
        catch (Exception caught) when (!stoppingToken.IsCancellationRequested)
        {
            problem = IsFromDatabase(caught)
                ? "Redeliver couldn't use its database, so it couldn't record the next replay."
                : "Something unexpected went wrong. Redeliver's log says what.";
            LogStopped(caught, job.Id);
        }

        // If the app is stopping, the job stays as it is, and is interrupted when the app starts again.
        await SaveAsync(
            async context =>
            {
                await SettleAsync(context, stoppingToken);
                await EndAsync(context, job.Id, problem, stoppingToken);
            },
            stoppingToken);
    }

    /// <summary>Fails if the job has to stop before the end. Returns early if someone has cancelled it.</summary>
    private async Task SendAllAsync(BulkReplay job, CancellationToken stoppingToken)
    {
        var timeForEach = TimeSpan.FromSeconds(1) / job.Rate;
        var sinceLast = new Stopwatch();
        var unanswered = 0;
        var next = await FindNextAsync(job, stoppingToken);
        while (next is not null)
        {
            sinceLast.Restart();
            var outcome = await ReplayAsync(job, next, stoppingToken);
            await SaveAsync(context => SaveOutcomeAsync(context, next, outcome, stoppingToken), stoppingToken);
            // One that was skipped says nothing about NATS, and sent nothing that the next has to keep a distance from.
            if (outcome.Outcome != BulkReplayOutcome.Skipped)
            {
                unanswered = outcome.IsNatsSilent ? unanswered + 1 : 0;
                ValidateAnswers(unanswered);
                await WaitAsync(timeForEach, sinceLast, stoppingToken);
            }

            next = await FindNextAsync(job, stoppingToken);
        }
    }

    /// <summary>
    /// Returns null once there are no more, or someone has cancelled the job. Fails if whoever started or
    /// resumed it may no longer replay.
    /// </summary>
    private async Task<BulkReplayItem?> FindNextAsync(BulkReplay job, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        var isRunning = await context.BulkReplays.AnyAsync(
            found => found.Id == job.Id && found.State == BulkReplayState.Running, cancellationToken);
        var next = isRunning ? await NextOf(context, job.Id).FirstOrDefaultAsync(cancellationToken) : null;
        if (next is not null)
        {
            var normalised = Usernames.Normalise(job.Sender);
            var sender = await context.Users.AsNoTracking()
                .SingleAsync(user => user.NormalisedUsername == normalised, cancellationToken);
            ValidateMayReplay(sender, job.SenderAction);
        }

        return next;
    }

    private async Task<ItemOutcome> ReplayAsync(BulkReplay job, BulkReplayItem item, CancellationToken cancellationToken)
    {
        ItemOutcome outcome;
        try
        {
            var result = await replays.ReplayAsync(item.FailureId, item.Version, job.Sender, cancellationToken, job.Id);
            outcome = new ItemOutcome(
                BulkReplayOutcome.Sent,
                result.IsRecorded
                    ? null
                    : $"Stored in {result.Stream} at sequence {result.Sequence}, but Redeliver couldn't save that, so the "
                        + "failure doesn't show it. Don't replay it again.");
        }
        catch (SendProblemException problem)
        {
            outcome = new ItemOutcome(BulkReplayOutcome.Failed, problem.Message, problem.IsNatsSilent);
        }
        catch (RefusedException refusal) when (refusal.StatusCode == StatusCodes.Status409Conflict)
        {
            outcome = new ItemOutcome(
                BulkReplayOutcome.Skipped, "Someone replayed, discarded or otherwise changed it after this started.");
        }
        catch (RefusedException refusal) when (refusal.StatusCode == StatusCodes.Status404NotFound)
        {
            outcome = new ItemOutcome(BulkReplayOutcome.Skipped, "It expired after this started.");
        }

        return outcome;
    }

    /// <summary>
    /// Keeps trying, because what this saves has already happened. If the app stops first, it finds out from the audit
    /// log when it starts again.
    /// </summary>
    private async Task SaveAsync(Func<RedeliverDbContext, Task> save, CancellationToken stoppingToken)
    {
        var problems = new LatestProblem();
        var isSaved = false;
        while (!isSaved)
        {
            try
            {
                await using var context = await database.OpenAsync(stoppingToken);
                await save(context);
                isSaved = true;
            }
            catch (Exception problem) when (IsFromDatabase(problem))
            {
                if (problems.IsNew(problem.Message))
                {
                    LogNotSaved(problem);
                }

                await Task.Delay(TimeBetweenChecks, stoppingToken);
            }
        }
    }

    private static IQueryable<BulkReplayItem> NextOf(RedeliverDbContext context, long id) =>
        context.BulkReplayItems.AsNoTracking()
            .Where(item => item.BulkReplayId == id && item.Outcome == BulkReplayOutcome.Waiting)
            .OrderBy(item => item.Position);

    private static Task<int> SaveOutcomeAsync(
        RedeliverDbContext context, BulkReplayItem item, ItemOutcome outcome, CancellationToken cancellationToken) =>
        context.BulkReplayItems
            .Where(found => found.BulkReplayId == item.BulkReplayId && found.Position == item.Position)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(found => found.Outcome, outcome.Outcome)
                    .SetProperty(found => found.Detail, outcome.Detail),
                cancellationToken);

    /// <summary>
    /// A message can have been on its way when a job stopped, also one that was cancelled, and only the audit log then
    /// knows of it. Used only while nothing is being sent.
    /// </summary>
    private static async Task SettleAsync(RedeliverDbContext context, CancellationToken cancellationToken)
    {
        var attempts = await context.BulkReplayItems.AsNoTracking()
            .Where(item => item.Outcome == BulkReplayOutcome.Waiting)
            .Join(
                context.AuditEntries.AsNoTracking(),
                item => new { Job = (long?)item.BulkReplayId, Failure = (long?)item.FailureId },
                entry => new { Job = entry.BulkReplayId, Failure = entry.FailureId },
                (item, entry) => new { Item = item, Entry = entry })
            .ToListAsync(cancellationToken);
        foreach (var attempt in attempts)
        {
            await SaveOutcomeAsync(context, attempt.Item, Describe(attempt.Entry), cancellationToken);
        }
    }

    /// <summary>Changes nothing if someone has cancelled the job.</summary>
    private static Task<int> EndAsync(
        RedeliverDbContext context, long id, string? problem, CancellationToken cancellationToken) =>
        context.BulkReplays
            .Where(job => job.Id == id && job.State == BulkReplayState.Running)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(job => job.State, problem is null ? BulkReplayState.Finished : BulkReplayState.Interrupted)
                    .SetProperty(job => job.Problem, problem)
                    .SetProperty(job => job.EndedAt, DateTimeOffset.UtcNow),
                cancellationToken);

    private static ItemOutcome Describe(AuditEntry attempt) =>
        attempt.Result switch
        {
            AuditResult.Succeeded => new ItemOutcome(BulkReplayOutcome.Sent, null),
            AuditResult.Unknown => new ItemOutcome(
                BulkReplayOutcome.Failed,
                "Redeliver didn't learn the result, so the message may or may not have been stored. Look for it in its "
                + "stream before you send it again."),
            _ => new ItemOutcome(BulkReplayOutcome.Failed, attempt.Detail)
        };

    /// <summary>Counts from the start of one replay to the start of the next. Waits whole milliseconds, never less.</summary>
    private static async Task WaitAsync(TimeSpan time, Stopwatch sinceLast, CancellationToken cancellationToken)
    {
        while (sinceLast.Elapsed < time)
        {
            await Task.Delay(
                TimeSpan.FromMilliseconds(Math.Ceiling((time - sinceLast.Elapsed).TotalMilliseconds)), cancellationToken);
        }
    }

    private static void ValidateAnswers(int unanswered)
    {
        if (unanswered == UnansweredAllowed)
        {
            throw new BulkReplayInterruptedException($"NATS didn't answer for {UnansweredAllowed} messages in a row.");
        }
    }

    private void ValidateMayReplay(User user, string action)
    {
        if (user.IsDisabled)
        {
            throw new BulkReplayInterruptedException($"{user.Username}, who {action} it, has been disabled.");
        }

        if (user.Role < Role.Operator)
        {
            throw new BulkReplayInterruptedException($"{user.Username}, who {action} it, is no longer an Operator.");
        }

        if (!user.UsesSingleSignOn && !singleSignOn.AllowsPassword(user.Role))
        {
            throw new BulkReplayInterruptedException($"{user.Username}, who {action} it, must use single sign-on.");
        }
    }

    private static bool IsFromDatabase(Exception problem) =>
        problem is RefusedException || DatabaseCheck.IsFromPostgres(problem);

    [LoggerMessage(LogLevel.Warning, "Bulk replay {Id} was interrupted: {Reason}")]
    private partial void LogInterrupted(long id, string reason);

    [LoggerMessage(LogLevel.Error, "Bulk replay {Id} was interrupted")]
    private partial void LogStopped(Exception problem, long id);

    [LoggerMessage(LogLevel.Error, "Redeliver couldn't save how far a bulk replay is, and keeps trying")]
    private partial void LogNotSaved(Exception problem);

    private sealed record ItemOutcome(BulkReplayOutcome Outcome, string? Detail, bool IsNatsSilent = false);
}

/// <summary>A bulk replay can't go on. The message says why, and is shown to the user.</summary>
public sealed class BulkReplayInterruptedException(string message) : Exception(message);
