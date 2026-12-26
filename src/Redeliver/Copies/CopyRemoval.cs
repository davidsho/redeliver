using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Redeliver.Failures;

namespace Redeliver.Copies;

/// <summary>
/// Deletes copies that aren't wanted any more. First it waits until every failure that may need the copy is saved, and
/// then a while for the stream to hold nothing for it, because a work queue keeps what it holds at that moment.
/// </summary>
public sealed class CopyRemoval(StreamCopies copies, PendingAnnouncements announcements, TimeProvider clock)
{
    /// <summary>
    /// How long to wait for a moment when the stream holds nothing for a copy to delete. A busy one may never have one.
    /// </summary>
    private static readonly TimeSpan TimeToHoldNothing = TimeSpan.FromMinutes(1);

    /// <summary>For each stream whose copy is being removed, the last failure that may need the copy.</summary>
    private readonly Dictionary<string, ulong> _lastFailures = [];

    /// <summary>For each stream whose copy is being removed, when those failures were found to be saved.</summary>
    private readonly Dictionary<string, DateTimeOffset> _savedSince = [];

    private readonly Dictionary<string, string> _leftBehind = [];

    /// <summary>What deleting copies left behind in their streams, in words for the page.</summary>
    public IReadOnlyDictionary<string, string> LeftBehind => _leftBehind;

    /// <summary>Goes one step further, and returns whether the copy is gone. The stream is null if there is none.</summary>
    public async Task<bool> TryDeleteAsync(string stream, INatsJSStream? original, CancellationToken cancellationToken) =>
        await AreFailuresSavedAsync(stream, cancellationToken)
        && await TryDeleteUnneededAsync(stream, original, cancellationToken);

    /// <summary>Forgets how far it got, because the copy is gone or is wanted again.</summary>
    public void Cancel(string stream)
    {
        _lastFailures.Remove(stream);
        _savedSince.Remove(stream);
    }

    private async Task<bool> AreFailuresSavedAsync(string stream, CancellationToken cancellationToken)
    {
        if (!_lastFailures.TryGetValue(stream, out var lastFailure))
        {
            lastFailure = await announcements.FindLastAsync(cancellationToken);
            _lastFailures.Add(stream, lastFailure);
        }

        var areSaved = !await announcements.HasUnsavedAsync(lastFailure, cancellationToken);
        if (!areSaved)
        {
            _savedSince.Remove(stream);
        }

        return areSaved;
    }

    private async Task<bool> TryDeleteUnneededAsync(
        string stream, INatsJSStream? original, CancellationToken cancellationToken)
    {
        _savedSince.TryAdd(stream, clock.GetUtcNow());
        var isOutOfTime = clock.GetUtcNow() - _savedSince[stream] >= TimeToHoldNothing;
        // Last, so that it is still right when the copy is deleted.
        var held = original is null ? 0 : await copies.CountHeldAsync(stream, cancellationToken) ?? 0;
        var isDeleting = held == 0 || isOutOfTime;
        if (isDeleting)
        {
            // Before deleting, because NATS may do it without its answer arriving. If the copy is then made again, newer
            // failures may need it. The time stays, so that a deletion that fails is tried again at once.
            _lastFailures.Remove(stream);
            await copies.DeleteAsync(stream, cancellationToken);
            Cancel(stream);
            // An interest stream removes them by itself.
            if (held > 0 && original!.Info.Config.Retention == StreamConfigRetention.Workqueue)
            {
                _leftBehind[stream] = DescribeLeftBehind(stream, held);
            }
        }

        return isDeleting;
    }

    private static string DescribeLeftBehind(string stream, long held) =>
        $"Its copy was deleted, but up to {held} {(held == 1 ? "message that was" : "messages that were")} already "
        + $"handled may stay in {stream} until NATS restarts.";
}
