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

    public async Task<IReadOnlyList<Receiver>> FindAsync(string subject, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeToAnswer);
        try
        {
            var copies = StoredCopies.Find(await lists.ListStreamsAsync(timeout.Token), subject);
            // A stream can store the message more than once, under different subjects.
            return await Task.WhenAll(copies
                .GroupBy(copy => copy.Stream, copy => copy.Subject)
                .Select(stream => FindConsumersAsync(stream.Key, [.. stream], timeout.Token)));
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

/// <summary>A stream that would store the message, and those of its consumers that would receive it.</summary>
public sealed record Receiver(string Stream, IReadOnlyList<string> Consumers);
