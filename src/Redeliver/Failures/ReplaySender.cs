using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Redeliver.Failures;

/// <summary>Sends a failure's message again, and finds out whether JetStream stored it.</summary>
public sealed partial class ReplaySender(NatsJSContext jetStream, ILogger<ReplaySender> logger)
{
    private static readonly TimeSpan TimeToFindStreams = TimeSpan.FromSeconds(3);

    /// <summary>The client also has a limit, but it doesn't count the time it waits for a connection.</summary>
    private static readonly TimeSpan TimeToConfirm = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Returns where the message was stored. Takes no cancellation, because a user who closes the page part way would
    /// leave nobody knowing the result.
    /// </summary>
    public async Task<StoredReplay> SendAsync(string subject, byte[]? headers, byte[] body)
    {
        ValidateSubject(subject);
        var sentHeaders = ReplayHeaders.From(headers);
        ValidateStreams(await FindStreamsAsync(subject));

        var answer = await PublishAsync(subject, sentHeaders, body);
        ValidateStored(answer);
        return new StoredReplay(answer.Stream!, (long)answer.Seq);
    }

    /// <summary>A plain message to one of these can change key-value data, or streams themselves.</summary>
    private static void ValidateSubject(string subject)
    {
        if (subject.StartsWith('$') || subject.StartsWith("_INBOX.", StringComparison.Ordinal))
        {
            throw NotAllowed($"NATS uses {subject} itself");
        }
    }

    private static void ValidateStreams(List<string> streams)
    {
        if (streams.Contains(PendingAnnouncements.Name))
        {
            throw NotAllowed($"Redeliver's own stream, {PendingAnnouncements.Name}, stores this subject");
        }

        if (streams.Count == 0)
        {
            throw NotStored("No stream stores this subject any more, so nothing was sent.");
        }
    }

    private static void ValidateStored(PubAckResponse answer)
    {
        if (answer.Error is not null)
        {
            throw NotStored($"JetStream refused the message, so it wasn't stored: {answer.Error.Description}.");
        }

        // A service that answers requests on the same subject can be faster than JetStream.
        if (string.IsNullOrEmpty(answer.Stream))
        {
            throw NotConfirmed();
        }
    }

    private static bool IsFromNats(Exception problem) => problem is NatsException or OperationCanceledException;

    private static ReplayProblemException NotAllowed(string reason) =>
        new(AuditResult.Refused, StatusCodes.Status403Forbidden, $"{reason}, so the message can't be replayed. Nothing was sent.");

    private static ReplayProblemException NotStored(string reason) =>
        new(AuditResult.Failed, StatusCodes.Status422UnprocessableEntity, reason);

    private static ReplayProblemException NotConfirmed() =>
        new(
            AuditResult.Unconfirmed,
            StatusCodes.Status504GatewayTimeout,
            "JetStream didn't confirm the message, so it may or may not have been stored. Look for it in its stream "
            + "before you replay it again.");

    private async Task<List<string>> FindStreamsAsync(string subject)
    {
        using var timeout = new CancellationTokenSource(TimeToFindStreams);
        try
        {
            var streams = new List<string>();
            await foreach (var name in jetStream.ListStreamNamesAsync(subject, timeout.Token))
            {
                streams.Add(name);
            }

            // Out of time between two pages, the client ends the list early without saying so.
            timeout.Token.ThrowIfCancellationRequested();

            return streams;
        }
        catch (Exception problem) when (IsFromNats(problem))
        {
            LogProblem(problem);
            throw new ReplayProblemException(
                AuditResult.Failed,
                StatusCodes.Status503ServiceUnavailable,
                "NATS didn't say which stream stores this subject. Nothing was sent. Try again shortly.");
        }
    }

    private async Task<PubAckResponse> PublishAsync(string subject, NatsHeaders? headers, byte[] body)
    {
        using var timeout = new CancellationTokenSource(TimeToConfirm);
        try
        {
            return await jetStream.PublishAsync(subject, body, headers: headers, cancellationToken: timeout.Token);
        }
        catch (NatsPayloadTooLargeException)
        {
            // The client checks this before it sends anything.
            throw NotStored("The message is too large for NATS with its headers renamed, so nothing was sent.");
        }
        catch (Exception problem) when (IsFromNats(problem))
        {
            LogProblem(problem);
            throw NotConfirmed();
        }
    }

    [LoggerMessage(LogLevel.Warning, "NATS didn't answer while Redeliver replayed a message")]
    private partial void LogProblem(Exception problem);
}

public sealed record StoredReplay(string Stream, long Sequence);
