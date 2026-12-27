using NATS.Client.JetStream.Models;

using Redeliver.Copies;

namespace Redeliver.Receivers;

/// <summary>
/// Asks NATS which streams and consumers would receive a message sent to a subject. If any of the answer is missing,
/// this fails, because whoever sends the message relies on the list being complete.
/// </summary>
public sealed partial class ReceiverFinder(CompleteLists lists, ILogger<ReceiverFinder> logger)
{
    /// <summary>For all the requests together. The page waits longer.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(5);

    public async Task<IReadOnlyList<Receiver>> FindAsync(string subject, CancellationToken cancellationToken) =>
        (await FindForAllAsync([subject], cancellationToken)).Receivers;

    /// <summary>
    /// Returns everyone who would receive a message sent to any of these subjects. Asks NATS once for the streams and
    /// once for the consumers of each, however many subjects there are.
    /// </summary>
    public async Task<FoundReceivers> FindForAllAsync(
        IReadOnlyCollection<string> subjects, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        try
        {
            var streams = await lists.ListStreamsAsync(timeout.Token);
            var copies = subjects.ToDictionary(subject => subject, subject => StoredCopies.Find(streams, subject));
            // A stream can store a message more than once, under different subjects.
            var receivers = await Task.WhenAll(copies.Values
                .SelectMany(found => found)
                .Distinct()
                .GroupBy(copy => copy.Stream, copy => copy.Subject)
                .Select(stream => FindConsumersAsync(stream.Key, [.. stream], timeout.Token)));
            return new FoundReceivers(
                receivers, [.. copies.Where(found => found.Value.Count == 0).Select(found => found.Key)]);
        }
        catch (IncompleteListException problem)
        {
            throw new RefusedException(
                StatusCodes.Status503ServiceUnavailable,
                $"Redeliver can't tell who would receive this message, because {problem.Message}");
        }
        catch (Exception problem) when (
            JetStreamErrors.IsFromNats(problem) && !cancellationToken.IsCancellationRequested)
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
        var consumers = await lists.ListConsumersAsync(stream, cancellationToken);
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

    [LoggerMessage(LogLevel.Warning, "Redeliver couldn't ask NATS who would receive a message")]
    private partial void LogProblem(Exception problem);
}

/// <summary>Who would receive a message, and those of the subjects that no stream stores.</summary>
public sealed record FoundReceivers(IReadOnlyList<Receiver> Receivers, IReadOnlyList<string> UnstoredSubjects);

/// <summary>A stream that would store the message, and those of its consumers that would receive it.</summary>
public sealed record Receiver(string Stream, IReadOnlyList<string> Consumers);
