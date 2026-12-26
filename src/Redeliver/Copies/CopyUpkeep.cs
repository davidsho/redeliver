using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Redeliver.Failures;

namespace Redeliver.Copies;

/// <summary>
/// Keeps a copy of each stream named in the settings, deletes those that aren't wanted any more, and finds out how each
/// copy is doing.
/// </summary>
public sealed partial class CopyUpkeep(
    StreamCopies copies,
    PendingAnnouncements announcements,
    CopySettings settings,
    TimeProvider clock,
    ILogger<CopyUpkeep> logger) : BackgroundService
{
    private static readonly TimeSpan TimeBetweenChecks = TimeSpan.FromSeconds(2);

    /// <summary>For each stream, so that one NATS can't answer for doesn't hold up the others for long.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long to wait for a moment when the stream holds nothing for a copy to delete. A busy one may never have one.
    /// </summary>
    private static readonly TimeSpan TimeToHoldNothing = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, LatestProblem> _latestProblems = [];

    /// <summary>The streams whose copy isn't wanted any more, with the last failure that may need it.</summary>
    private readonly Dictionary<string, (DateTimeOffset Since, ulong LastFailure)> _unwanted = [];

    /// <summary>What deleting a copy left behind in its stream.</summary>
    private readonly Dictionary<string, string> _leftBehind = [];

    private volatile IReadOnlyList<CopyStatus> _statuses = [.. settings.Streams.Select(stream => new CopyStatus(stream))];

    /// <summary>The streams in the settings, in that order, and then any others whose copy is being deleted.</summary>
    public IReadOnlyList<CopyStatus> Statuses => _statuses;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeBetweenChecks);
        // The settings change only when the app restarts, so once these are gone there won't be more.
        IReadOnlyList<string>? unconfigured = null;
        do
        {
            unconfigured = unconfigured is { Count: 0 } ? unconfigured : await TryListUnconfiguredAsync(stoppingToken);
            var statuses = new List<CopyStatus>();
            foreach (var stream in settings.Streams)
            {
                statuses.Add(await CheckAsync(stream, KeepAsync, stoppingToken));
            }

            foreach (var stream in unconfigured ?? [])
            {
                statuses.Add(await CheckAsync(stream, RemoveUnconfiguredAsync, stoppingToken));
            }

            var gone = _leftBehind.Where(left => statuses.All(status => status.Stream != left.Key));
            _statuses = [.. statuses.Where(IsWorthShowing), .. gone.Select(left => new CopyStatus(left.Key, left.Value))];
        }
        while ((settings.Streams.Count > 0 || unconfigured is not { Count: 0 })
            && await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>A stream that isn't configured is only of interest while its copy is there.</summary>
    private bool IsWorthShowing(CopyStatus status) =>
        settings.Streams.Contains(status.Stream) || status.Problem is not null;

    /// <summary>Returns null if NATS doesn't answer.</summary>
    private async Task<IReadOnlyList<string>?> TryListUnconfiguredAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? unconfigured = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        try
        {
            unconfigured = [.. (await copies.ListCopiedAsync(timeout.Token)).Except(settings.Streams)];
        }
        catch (Exception problem) when (IsFromNats(problem) && !cancellationToken.IsCancellationRequested)
        {
            // The page says that NATS doesn't answer, and this tries again.
        }

        return unconfigured;
    }

    private async Task<CopyStatus> CheckAsync(
        string stream, Func<string, CancellationToken, Task<CopyStatus>> checkAsync, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        CopyStatus status;
        try
        {
            status = await checkAsync(stream, timeout.Token);
        }
        catch (CopyProblemException problem)
        {
            status = new CopyStatus(stream, problem.Message);
        }
        catch (Exception problem) when (IsFromNats(problem) && !cancellationToken.IsCancellationRequested)
        {
            var reason = problem is NatsJSApiException refused
                ? $"NATS said: {refused.Error.Description}"
                : "NATS didn't answer. Check that Redeliver's NATS user has the permissions in the README";
            status = new CopyStatus(stream, $"Redeliver couldn't check or change its copy of {stream}. {reason}.");
        }

        LogIfChanged(status);
        return status;
    }

    /// <summary>The client reports a request that got no answer as cancelled.</summary>
    private static bool IsFromNats(Exception problem) => problem is NatsException or OperationCanceledException;

    private async Task<CopyStatus> KeepAsync(string stream, CancellationToken cancellationToken)
    {
        ValidateNotOwn(stream);
        var original = await copies.FindStreamAsync(stream, cancellationToken)
            ?? throw new CopyProblemException($"There is no stream {stream}. Redeliver copies it once there is one.");
        var copy = await copies.FindCopyAsync(stream, cancellationToken);
        var refusal = FindReasonNotToCopy(original.Info.Config);
        // A stream that was created again starts its sequences again, so the old copy can't follow it.
        var isOutdated = copy is not null && copy.Info.Created < original.Info.Created;
        var isGone = copy is null;
        if (copy is not null && (refusal is not null || isOutdated))
        {
            isGone = await TryDeleteAsync(stream, original, cancellationToken);
        }

        if (refusal is not null)
        {
            throw new CopyProblemException($"{refusal} {_leftBehind.GetValueOrDefault(stream)}".TrimEnd());
        }

        if (isOutdated && !isGone)
        {
            throw new CopyProblemException(
                $"{stream} was created again. Redeliver copies it once it has saved the failures from before.");
        }

        _unwanted.Remove(stream);
        return await ReadStatusAsync(
            original, await copies.PrepareAsync(stream, cancellationToken), cancellationToken);
    }

    private static void ValidateNotOwn(string stream)
    {
        if (stream == PendingAnnouncements.Name || StreamCopies.IsCopy(stream))
        {
            throw new CopyProblemException($"{stream} is Redeliver's own stream, so it isn't copied.");
        }
    }

    /// <summary>Returns null if it can be copied.</summary>
    private static string? FindReasonNotToCopy(StreamConfig stream)
    {
        string? reason = null;
        if (stream.Retention == StreamConfigRetention.Limits)
        {
            reason = $"{stream.Name} isn't copied, because it keeps terminated messages itself. "
                + "Only work-queue and interest streams need a copy.";
        }
        else if (stream.MaxMsgs > 0 || stream.MaxBytes > 0 || stream.MaxMsgsPerSubject > 0)
        {
            reason = $"{stream.Name} isn't copied, because it has a limit on its messages or size. Messages it keeps for "
                + "the copy could fill it, and it would then refuse or lose others.";
        }

        return reason;
    }

    private async Task<CopyStatus> ReadStatusAsync(
        INatsJSStream original, INatsJSStream copy, CancellationToken cancellationToken)
    {
        var stream = original.Info.Config.Name!;
        var error = copy.Info.Mirror?.Error?.Description;
        var held = await copies.CountHeldAsync(stream, cancellationToken);
        // NATS's own number is 0 while the copy is paused. A message that isn't copied yet is still in the stream, so
        // there can't be more of those than it holds.
        var behind = Math.Clamp(
            (long)original.Info.State.LastSeq - (long)copy.Info.State.LastSeq, 0, original.Info.State.Messages);
        return new CopyStatus(
            stream,
            error is null ? null : $"NATS can't copy {stream}: {error}.",
            held is null ? null : new CopyProgress(behind, held.Value, copy.Info.State.Bytes));
    }

    private async Task<CopyStatus> RemoveUnconfiguredAsync(string stream, CancellationToken cancellationToken)
    {
        var original = await copies.FindStreamAsync(stream, cancellationToken);
        var isGone = await copies.FindCopyAsync(stream, cancellationToken) is null
            || await TryDeleteAsync(stream, original, cancellationToken);
        return new CopyStatus(
            stream,
            isGone
                ? _leftBehind.GetValueOrDefault(stream)
                : $"Redeliver is removing its copy of {stream}, because COPY_STREAMS doesn't name it any more.");
    }

    /// <summary>
    /// Deletes the copy once every failure that may need it is saved, and the stream holds nothing for it or that takes
    /// too long. Returns whether it is gone.
    /// </summary>
    private async Task<bool> TryDeleteAsync(string stream, INatsJSStream? original, CancellationToken cancellationToken)
    {
        if (!_unwanted.TryGetValue(stream, out var unwanted))
        {
            unwanted = (clock.GetUtcNow(), await announcements.FindLastAsync(cancellationToken));
            _unwanted.Add(stream, unwanted);
        }

        var held = original is null ? 0 : await copies.CountHeldAsync(stream, cancellationToken) ?? 0;
        var isOutOfTime = clock.GetUtcNow() - unwanted.Since >= TimeToHoldNothing;
        var isDeleting = (held == 0 || isOutOfTime)
            && !await announcements.HasUnsavedAsync(unwanted.LastFailure, cancellationToken);
        if (isDeleting)
        {
            await copies.DeleteAsync(stream, cancellationToken);
            _unwanted.Remove(stream);
            // An interest stream removes them by itself.
            if (held > 0 && original!.Info.Config.Retention == StreamConfigRetention.Workqueue)
            {
                _leftBehind[stream] = $"Its copy was deleted, but up to {held} messages that were already handled may "
                    + $"stay in {stream} until NATS restarts.";
            }
        }

        return isDeleting;
    }

    private void LogIfChanged(CopyStatus status)
    {
        if (!_latestProblems.TryGetValue(status.Stream, out var latest))
        {
            latest = new LatestProblem();
            _latestProblems.Add(status.Stream, latest);
        }

        if (latest.IsNew(status.Problem))
        {
            LogProblem(status.Problem!);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Keep a copy: {Problem}")]
    private partial void LogProblem(string problem);
}
