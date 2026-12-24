using System.Diagnostics;

using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Redeliver.Streams;

/// <summary>
/// Finds the messages in a stream whose subject matches. Uses only the request for the first match at or after a
/// sequence, which needs no consumer and works for every kind of stream. NATS has no such request for the match before
/// a sequence, so that one is searched for.
/// </summary>
public sealed class MessageSearch(INatsJSStream stream, string subject)
{
    /// <summary>After this long, a list ends early rather than keep someone waiting. The next page carries on.</summary>
    private static readonly TimeSpan TimeToCollect = TimeSpan.FromSeconds(3);

    private readonly long _startedAt = Stopwatch.GetTimestamp();

    private bool IsOutOfTime => Stopwatch.GetElapsedTime(_startedAt) > TimeToCollect;

    /// <summary>Returns null if there is none.</summary>
    public async Task<StoredMessage?> FindFromAsync(long sequence, CancellationToken cancellationToken)
    {
        StoredMessage? found = null;
        try
        {
            var request = new StreamMsgGetRequest { Seq = (ulong)Math.Max(sequence, 1), NextBySubj = subject };
            found = (await stream.GetAsync(request, cancellationToken)).Message;
        }
        catch (NatsJSApiException problem) when (problem.Error.ErrCode == JetStreamErrors.MessageNotFound)
        {
            // Nothing from there on matches.
        }

        return found;
    }

    /// <summary>Returns the first match stored at the time or later, or null. Later messages have later times.</summary>
    public async Task<StoredMessage?> FindFromAsync(DateTimeOffset time, long last, CancellationToken cancellationToken)
    {
        StoredMessage? found = null;
        var low = 1L;
        var high = last + 1;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            var next = await FindBetweenAsync(middle, high, cancellationToken);
            if (next is not null && next.Time < time)
            {
                low = (long)next.Seq + 1;
            }
            else
            {
                found = next ?? found;
                high = middle;
            }
        }

        return found;
    }

    /// <summary>Returns up to this many of the matches that follow the sequence, oldest first.</summary>
    public async Task<List<StoredMessage>> CollectAfterAsync(
        long sequence, int count, CancellationToken cancellationToken)
    {
        var found = new List<StoredMessage>();
        var next = await FindFromAsync(sequence + 1, cancellationToken);
        while (next is not null && found.Count < count)
        {
            found.Add(next);
            next = found.Count < count && !IsOutOfTime
                ? await FindFromAsync((long)next.Seq + 1, cancellationToken)
                : null;
        }

        return found;
    }

    /// <summary>Returns up to this many of the matches that come before the sequence, newest first.</summary>
    public async Task<List<StoredMessage>> CollectBeforeAsync(
        long sequence, int count, CancellationToken cancellationToken)
    {
        var found = new List<StoredMessage>();
        var first = await FindFromAsync(1, cancellationToken);
        var end = sequence;
        // The next match is probably about as far away as the last one was.
        var distance = 1L;
        while (first is not null && (long)first.Seq < end && found.Count < count
            && (found.Count == 0 || !IsOutOfTime))
        {
            var previous = await FindLastBeforeAsync(end, (long)first.Seq, distance, cancellationToken);
            if (previous is null)
            {
                // The first one has been removed in the meantime.
                first = null;
            }
            else
            {
                found.Add(previous);
                distance = end - (long)previous.Seq;
                end = (long)previous.Seq;
            }
        }

        return found;
    }

    /// <summary>
    /// Looks further and further back until there is a match, and then for a later one between it and the end. Takes few
    /// requests even if millions of other messages are in between.
    /// </summary>
    private async Task<StoredMessage?> FindLastBeforeAsync(
        long end, long first, long distance, CancellationToken cancellationToken)
    {
        StoredMessage? found = null;
        // Nothing matches from here to the end.
        var high = end;
        while (found is null && high > first)
        {
            var start = Math.Max(first, high - distance);
            found = await FindBetweenAsync(start, high, cancellationToken);
            high = found is null ? start : high;
            distance *= 2;
        }

        var low = found is null ? high : (long)found.Seq + 1;
        // There is often nothing left, which asking for the next one shows at once.
        var middle = low;
        while (low < high)
        {
            var next = await FindBetweenAsync(middle, high, cancellationToken);
            found = next ?? found;
            low = next is null ? low : (long)next.Seq + 1;
            high = next is null ? middle : high;
            middle = low + ((high - low) / 2);
        }

        return found;
    }

    /// <summary>Returns the first match from the start up to the end, which isn't included, or null.</summary>
    private async Task<StoredMessage?> FindBetweenAsync(long start, long end, CancellationToken cancellationToken)
    {
        var next = await FindFromAsync(start, cancellationToken);
        return next is not null && (long)next.Seq < end ? next : null;
    }
}
