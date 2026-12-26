using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Redeliver.Copies;
using Redeliver.Failures;

namespace Redeliver.Streams;

/// <summary>
/// Reads the account's streams and their messages, by sequence and without a consumer, so that nothing in the stream
/// changes. Leaves out Redeliver's own streams.
/// </summary>
public sealed partial class AccountStreams(
    NatsJSContext jetStream, ConnectionCheck natsCheck, ILogger<AccountStreams> logger)
{
    private const int PageSize = 50;
    private const string AnySubject = ">";

    /// <summary>Less than the 10 seconds the page waits, so that it can say what is wrong.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(8);

    // Apart, because listing needs a permission of its own, so it can keep failing while reading works.
    private readonly LatestProblem _listingProblem = new();
    private readonly LatestProblem _readingProblem = new();

    public Task<List<StreamSummary>> ListAsync(CancellationToken cancellationToken) =>
        AskAsync(
            _listingProblem,
            async token =>
            {
                var streams = new List<StreamSummary>();
                await foreach (var stream in jetStream.ListStreamsAsync(cancellationToken: token))
                {
                    streams.Add(StreamSummary.Of(stream));
                }

                return streams.Where(stream => !IsOwn(stream.Name)).ToList();
            },
            cancellationToken);

    public Task<StreamSummary> FindAsync(string name, CancellationToken cancellationToken) =>
        AskAsync(_readingProblem, async token => StreamSummary.Of(await OpenAsync(name, token)), cancellationToken);

    public Task<StoredMessage> ReadMessageAsync(string name, long sequence, CancellationToken cancellationToken) =>
        AskAsync(
            _readingProblem,
            async token =>
            {
                var stream = await OpenAsync(name, token);
                if (sequence < 1)
                {
                    throw NoMessage(sequence);
                }

                try
                {
                    return (await stream.GetAsync(new StreamMsgGetRequest { Seq = (ulong)sequence }, token)).Message;
                }
                catch (NatsJSApiException problem) when (problem.Error.ErrCode == JetStreamErrors.MessageNotFound)
                {
                    throw NoMessage(sequence);
                }
            },
            cancellationToken);

    public Task<MessagePage> ReadPageAsync(string name, MessagePlace place, CancellationToken cancellationToken) =>
        AskAsync(
            _readingProblem,
            async token =>
            {
                var stream = await OpenAsync(name, token);
                var last = (long)stream.Info.State.LastSeq;
                var search = new MessageSearch(stream, string.IsNullOrEmpty(place.Subject) ? AnySubject : place.Subject);
                var target = await FindTargetAsync(search, place, last, token);
                var newestFirst = await CollectAsync(search, place, target, last, token);

                var hasMessages = newestFirst.Count > 0;
                var hasNewer = hasMessages
                    && await search.FindFromAsync((long)newestFirst[0].Seq + 1, token) is not null;
                var first = hasMessages ? await search.FindFromAsync(1, token) : null;
                return new MessagePage(
                    StreamSummary.Of(stream),
                    newestFirst.Select(ListedMessage.Of),
                    (long?)target?.Seq,
                    hasNewer,
                    HasOlder: first is not null && first.Seq < newestFirst[^1].Seq);
            },
            cancellationToken);

    private static async Task<StoredMessage?> FindTargetAsync(
        MessageSearch search, MessagePlace place, long last, CancellationToken cancellationToken)
    {
        StoredMessage? target = null;
        if (place.At is not null)
        {
            target = await search.FindFromAsync(place.At.Value, cancellationToken);
        }
        else if (place.Time is not null)
        {
            target = await search.FindFromAsync(place.Time.Value, last, cancellationToken);
        }

        return target;
    }

    /// <summary>Returns the messages on both sides of the target, or else those next to where the last page ended.</summary>
    private static async Task<List<StoredMessage>> CollectAsync(
        MessageSearch search, MessagePlace place, StoredMessage? target, long last, CancellationToken cancellationToken)
    {
        List<StoredMessage> newer = [];
        List<StoredMessage> older = [];
        if (target is not null)
        {
            var sequence = (long)target.Seq;
            newer = await search.CollectAfterAsync(sequence, PageSize / 2, cancellationToken);
            older = await search.CollectBeforeAsync(sequence, PageSize - newer.Count - 1, cancellationToken);
            older.Insert(0, target);
        }
        else if (place.After is not null)
        {
            newer = await search.CollectAfterAsync(Math.Min(place.After.Value, last), PageSize, cancellationToken);
        }
        else
        {
            older = await search.CollectBeforeAsync(place.Before ?? last + 1, PageSize, cancellationToken);
        }

        return [.. newer.AsEnumerable().Reverse(), .. older];
    }

    private static bool IsOwn(string? stream) => stream == PendingAnnouncements.Name || StreamCopies.IsCopy(stream);

    private static RefusedException NoMessage(long sequence) =>
        new(StatusCodes.Status404NotFound, $"Message {sequence} is no longer in the stream.");

    private async Task<INatsJSStream> OpenAsync(string name, CancellationToken cancellationToken)
    {
        if (IsOwn(name) || !StreamName.IsPossible(name))
        {
            throw NoStream(name);
        }

        try
        {
            return await jetStream.GetStreamAsync(name, cancellationToken: cancellationToken);
        }
        catch (NatsJSApiException problem) when (problem.Error.ErrCode == JetStreamErrors.StreamNotFound)
        {
            throw NoStream(name);
        }
    }

    private static RefusedException NoStream(string name) =>
        new(StatusCodes.Status404NotFound, $"There is no stream {name}. It may have been deleted.");

    /// <summary>Says why if NATS doesn't answer. The client reports a request that got no answer as cancelled.</summary>
    private async Task<T> AskAsync<T>(
        LatestProblem latestProblem, Func<CancellationToken, Task<T>> ask, CancellationToken cancellationToken)
    {
        var wasAnswering = natsCheck.WasAnswering;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        try
        {
            var answer = await ask(timeout.Token);
            latestProblem.IsNew(null);
            return answer;
        }
        catch (Exception problem) when (
            problem is NatsException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Otherwise ConnectionCheck logs why NATS doesn't answer. Its last answer comes first, because asking again
            // after the whole time to answer could take longer than the page waits.
            var isWorthLogging = wasAnswering && natsCheck.WasAnswering
                && await natsCheck.IsAnsweringAsync(cancellationToken);
            if (latestProblem.IsNew(isWorthLogging ? problem.Message : null))
            {
                LogProblem(problem);
            }

            throw new RefusedException(
                StatusCodes.Status503ServiceUnavailable, "Redeliver can't read from NATS at the moment. Its log says why.");
        }
    }

    [LoggerMessage(LogLevel.Warning, "Redeliver couldn't read a stream")]
    private partial void LogProblem(Exception problem);
}

/// <summary>
/// Which messages to show: those before or after a sequence, or around the first at or after a sequence or time. The
/// newest if none is given. The subject can hold NATS wildcards.
/// </summary>
public sealed record MessagePlace(string? Subject, long? Before, long? After, long? At, DateTimeOffset? Time);

public sealed record StreamSummary(string Name, long Messages)
{
    public static StreamSummary Of(INatsJSStream stream) =>
        new(stream.Info.Config.Name!, (long)stream.Info.State.Messages);
}

/// <summary>
/// The newest message comes first. Target is the one that was jumped to, or null if there was none that late. The
/// stream's count is of all its messages, whatever the subject.
/// </summary>
public sealed record MessagePage(
    StreamSummary Stream, IEnumerable<ListedMessage> Messages, long? Target, bool HasNewer, bool HasOlder);

/// <summary>A message without its content. The size is that of the body.</summary>
public sealed record ListedMessage(long Sequence, string Subject, DateTimeOffset StoredAt, long Size)
{
    public static ListedMessage Of(StoredMessage message) =>
        new((long)message.Seq, message.Subject, message.Time, message.Data.Length);
}
