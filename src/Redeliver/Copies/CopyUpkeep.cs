using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Redeliver.Failures;

namespace Redeliver.Copies;

/// <summary>
/// Keeps a copy of each stream named in the settings, has those that aren't wanted any more removed, and finds out how
/// each copy is doing.
/// </summary>
public sealed partial class CopyUpkeep(
    StreamCopies copies,
    CopyRemoval removal,
    CopySettings settings,
    ConnectionCheck natsCheck,
    TimeProvider clock,
    ILogger<CopyUpkeep> logger) : BackgroundService
{
    private static readonly TimeSpan TimeBetweenChecks = TimeSpan.FromSeconds(2);

    /// <summary>For each stream, so that one NATS can't answer for doesn't hold up the others for long.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(5);

    /// <summary>How often to look for copies that aren't wanted while there are none.</summary>
    private static readonly TimeSpan TimeBetweenSearches = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, LatestProblem> _latestProblems = [];

    private readonly LatestProblem _latestSearchProblem = new();

    /// <summary>Whether NATS was answering before this round of checks, because it may have returned since.</summary>
    private bool _wasAnswering;

    private volatile IReadOnlyList<CopyStatus> _statuses = [.. settings.Streams.Select(stream => new CopyStatus(stream))];

    /// <summary>The streams in the settings, in that order, and then any others whose copy is being deleted.</summary>
    public IReadOnlyList<CopyStatus> Statuses => _statuses;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeBetweenChecks);
        IReadOnlyList<string>? unconfigured = null;
        var searchedAt = DateTimeOffset.MinValue;
        do
        {
            _wasAnswering = natsCheck.WasAnswering;
            // Never stops looking, because during an update the old Redeliver can still make a copy after this one
            // has deleted it.
            if (unconfigured is not { Count: 0 } || clock.GetUtcNow() - searchedAt >= TimeBetweenSearches)
            {
                unconfigured = await TryListUnconfiguredAsync(stoppingToken);
                searchedAt = clock.GetUtcNow();
            }

            var statuses = new List<CopyStatus>();
            foreach (var stream in settings.Streams)
            {
                statuses.Add(await CheckAsync(stream, KeepAsync, stoppingToken));
            }

            foreach (var stream in unconfigured ?? [])
            {
                statuses.Add(await CheckAsync(stream, RemoveUnconfiguredAsync, stoppingToken));
            }

            var gone = removal.LeftBehind.Where(left => statuses.All(status => status.Stream != left.Key));
            _statuses = [.. statuses.Where(IsWorthShowing), .. gone.Select(left => new CopyStatus(left.Key, left.Value))];
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>A stream that isn't configured is only of interest while its copy is there.</summary>
    private bool IsWorthShowing(CopyStatus status) =>
        settings.Streams.Contains(status.Stream) || status.Problem is not null;

    /// <summary>Returns null if NATS doesn't answer.</summary>
    private async Task<IReadOnlyList<string>?> TryListUnconfiguredAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? unconfigured = null;
        string? description = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        try
        {
            unconfigured = [.. (await copies.ListCopiedAsync(timeout.Token)).Except(settings.Streams)];
        }
        catch (Exception problem) when (IsExpected(problem) && !cancellationToken.IsCancellationRequested)
        {
            description = "Redeliver couldn't look for copies of streams that COPY_STREAMS doesn't name any more, "
                + $"and keeps trying. {FindReason(problem)}";
        }

        await LogIfNewAsync(_latestSearchProblem, description, cancellationToken);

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
        catch (Exception problem) when (IsExpected(problem) && !cancellationToken.IsCancellationRequested)
        {
            status = new CopyStatus(
                stream, $"Redeliver couldn't check or change its copy of {stream}. {FindReason(problem)}");
        }

        await LogIfChangedAsync(status, cancellationToken);
        return status;
    }

    private static bool IsExpected(Exception problem) =>
        problem is IncompleteListException || JetStreamErrors.IsFromNats(problem);

    private static string FindReason(Exception problem) => problem switch
    {
        NatsJSApiException refused => $"NATS said: {refused.Error.Description}.",
        IncompleteListException incomplete => incomplete.Message,
        _ => "NATS didn't answer. Check that Redeliver's NATS user has the permissions in the README."
    };

    private async Task<CopyStatus> KeepAsync(string stream, CancellationToken cancellationToken)
    {
        ValidateNotOwn(stream);
        var original = await copies.FindStreamAsync(stream, cancellationToken)
            ?? throw new CopyProblemException($"There is no stream {stream}. Redeliver copies it once there is one.");
        var copy = await copies.FindCopyAsync(stream, cancellationToken);
        var refusal = FindReasonNotToCopy(original.Info.Config);
        if (refusal is not null)
        {
            if (copy is not null)
            {
                await removal.TryDeleteAsync(stream, original, cancellationToken);
            }

            throw new CopyProblemException($"{refusal} {removal.LeftBehind.GetValueOrDefault(stream)}".TrimEnd());
        }

        // A stream that was created again starts its sequences again, so the old copy can't follow it.
        var isOutdated = copy is not null && copy.Info.Created < original.Info.Created;
        if (isOutdated && !await removal.TryDeleteAsync(stream, original, cancellationToken))
        {
            throw new CopyProblemException(
                $"{stream} was created again. Redeliver copies it once it has removed the old copy.");
        }

        removal.Cancel(stream);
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
        // NATS's own number is 0 while the copy is paused. The stream holds every message that isn't copied yet, so
        // there can't be more of those. The sequences can be further apart, because they count removed messages too.
        var behind = Math.Clamp((long)original.Info.State.LastSeq - (long)copy.Info.State.LastSeq, 0, held ?? 0);
        return new CopyStatus(
            stream,
            error is null ? null : $"NATS can't copy {stream}: {error}.",
            held is null ? null : new CopyProgress(behind, held.Value, copy.Info.State.Bytes));
    }

    private async Task<CopyStatus> RemoveUnconfiguredAsync(string stream, CancellationToken cancellationToken)
    {
        var original = await copies.FindStreamAsync(stream, cancellationToken);
        var isGone = await copies.FindCopyAsync(stream, cancellationToken) is null
            || await removal.TryDeleteAsync(stream, original, cancellationToken);
        return new CopyStatus(
            stream,
            isGone
                ? removal.LeftBehind.GetValueOrDefault(stream)
                : $"Redeliver is removing its copy of {stream}, because COPY_STREAMS doesn't name it any more.");
    }

    private async Task LogIfChangedAsync(CopyStatus status, CancellationToken cancellationToken)
    {
        if (!_latestProblems.TryGetValue(status.Stream, out var latest))
        {
            latest = new LatestProblem();
            _latestProblems.Add(status.Stream, latest);
        }

        await LogIfNewAsync(latest, status.Problem, cancellationToken);
    }

    private async Task LogIfNewAsync(LatestProblem latest, string? problem, CancellationToken cancellationToken)
    {
        // Otherwise ConnectionCheck logs why NATS doesn't answer.
        var isWorthLogging = problem is not null
            && _wasAnswering && await natsCheck.IsAnsweringAsync(cancellationToken);
        if (latest.IsNew(isWorthLogging ? problem : null))
        {
            LogProblem(problem!);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Keep a copy: {Problem}")]
    private partial void LogProblem(string problem);
}
