using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Redeliver.Copies;

namespace Redeliver.Receivers;

/// <summary>
/// Asks NATS which streams and consumers would receive a message sent to a subject. If any of the answer is missing,
/// this fails, because whoever sends the message relies on the list being complete.
/// </summary>
public sealed partial class ReceiverFinder(NatsJSContext jetStream, ILogger<ReceiverFinder> logger)
{
    /// <summary>For all the requests together. The page waits longer.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(5);

    public async Task<IReadOnlyList<Receiver>> FindAsync(string subject, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        try
        {
            var copies = StoredCopies.Find(await ListStreamsAsync(timeout.Token), subject);
            // A stream can store the message more than once, under different subjects.
            return await Task.WhenAll(copies
                .GroupBy(copy => copy.Stream, copy => copy.Subject)
                .Select(stream => FindConsumersAsync(stream.Key, [.. stream], timeout.Token)));
        }
        catch (Exception problem) when (
            problem is NatsException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            LogProblem(problem);
            throw new RefusedException(
                StatusCodes.Status503ServiceUnavailable,
                "NATS didn't say which streams and consumers would receive this message. Try again shortly. If it keeps "
                + "happening, check that Redeliver's NATS user has the permissions in the README.");
        }
    }

    private async Task<Receiver> FindConsumersAsync(
        string stream, IReadOnlyCollection<string> subjects, CancellationToken cancellationToken)
    {
        var consumers = await ListConsumersAsync(stream, cancellationToken);
        return new Receiver(
            stream,
            [
                .. consumers
                    // The mirror it fills is listed as a stream.
                    .Where(consumer => !StreamCopies.FillsMirror(consumer.Config))
                    .Where(consumer => subjects.Any(subject => Takes(consumer.Config, subject)))
                    .Select(consumer => consumer.Name)
            ]);
    }

    private static bool Takes(ConsumerConfig consumer, string subject)
    {
        ICollection<string> filters = consumer.FilterSubjects is { Count: > 0 } several
            ? several
            : [string.IsNullOrEmpty(consumer.FilterSubject) ? SubjectFilter.Everything : consumer.FilterSubject];
        return SubjectFilter.MatchesAny(filters, subject);
    }

    // The client can list both, but it drops the names of those NATS couldn't describe.

    private Task<List<StreamConfig>> ListStreamsAsync(CancellationToken cancellationToken) =>
        ListAsync(async offset =>
        {
            var page = await jetStream.JSRequestResponseAsync<StreamListRequest, StreamListResponse>(
                $"{jetStream.Opts.Prefix}.STREAM.LIST", new StreamListRequest { Offset = offset }, cancellationToken);
            return new Page<StreamConfig>([.. page.Streams.Select(stream => stream.Config)], page.Total, page.Missing);
        });

    private Task<List<ConsumerInfo>> ListConsumersAsync(string stream, CancellationToken cancellationToken) =>
        ListAsync(async offset =>
        {
            var page = await jetStream.JSRequestResponseAsync<ConsumerListRequest, ConsumerListResponse>(
                $"{jetStream.Opts.Prefix}.CONSUMER.LIST.{stream}", new ConsumerListRequest { Offset = offset }, cancellationToken);
            return new Page<ConsumerInfo>(page.Consumers, page.Total, page.Missing);
        });

    private static async Task<List<T>> ListAsync<T>(Func<int, Task<Page<T>>> readPageAsync)
    {
        var all = new List<T>();
        Page<T> page;
        do
        {
            page = await readPageAsync(all.Count);
            ValidateComplete(page.Missing);
            all.AddRange(page.Items);
        }
        while (page.Items.Count > 0 && all.Count < page.Total);

        return all;
    }

    private static void ValidateComplete(ICollection<string>? missing)
    {
        if (missing is { Count: > 0 })
        {
            throw new RefusedException(
                StatusCodes.Status503ServiceUnavailable,
                "Redeliver can't tell who would receive this message, because NATS can't describe these at the moment: "
                + $"{string.Join(", ", missing)}.");
        }
    }

    [LoggerMessage(LogLevel.Warning, "Redeliver couldn't ask NATS who would receive a message")]
    private partial void LogProblem(Exception problem);

    private sealed record Page<T>(ICollection<T> Items, int Total, ICollection<string>? Missing);
}

/// <summary>A stream that would store the message, and those of its consumers that would receive it.</summary>
public sealed record Receiver(string Stream, IReadOnlyList<string> Consumers);
