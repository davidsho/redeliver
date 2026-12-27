using System.Globalization;

using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Redeliver.Streams;

namespace Redeliver.Failures;

/// <summary>Sends a replay, an edited copy or a new message, and finds out whether JetStream stored it.</summary>
public sealed partial class MessageSender(NatsJSContext jetStream, ILogger<MessageSender> logger)
{
    private static readonly TimeSpan TimeToFindStreams = TimeSpan.FromSeconds(3);

    /// <summary>The client also has a limit, but it doesn't count the time it waits for a connection.</summary>
    private static readonly TimeSpan TimeToConfirm = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Returns where the message was stored. Takes no cancellation, because a user who closes the page part way would
    /// leave nobody knowing the result.
    /// </summary>
    public async Task<StoredPlace> SendAsync(string subject, NatsHeaders? headers, byte[] body)
    {
        ValidateNotReserved(subject);
        ValidateStreams(await FindStreamsAsync(subject));

        var answer = await PublishAsync(subject, headers, body);
        ValidateStored(answer);
        return new StoredPlace(answer.Stream!, (long)answer.Seq);
    }

    /// <summary>A plain message to one of these can change key-value data, or streams themselves.</summary>
    public static void ValidateNotReserved(string subject)
    {
        if (subject.StartsWith('$') || subject.StartsWith("_INBOX.", StringComparison.Ordinal))
        {
            throw NotAllowed($"NATS uses {subject} itself");
        }
    }

    private static void ValidateStreams(List<string> streams)
    {
        if (streams.Find(AccountStreams.IsOwn) is { } own)
        {
            throw NotAllowed($"Redeliver's own stream, {own}, stores this subject");
        }

        if (streams.Count == 0)
        {
            throw NotStored("No stream stores this subject, so nothing was sent.");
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

    private static SendProblemException NotAllowed(string reason) =>
        new(AuditResult.Refused, StatusCodes.Status403Forbidden, $"{reason}, so Redeliver sends no messages to it. Nothing was sent.");

    private static SendProblemException NotStored(string reason) =>
        new(AuditResult.Failed, StatusCodes.Status422UnprocessableEntity, reason);

    private static SendProblemException NotConfirmed() =>
        new(
            AuditResult.Unconfirmed,
            StatusCodes.Status504GatewayTimeout,
            "JetStream didn't confirm the message, so it may or may not have been stored. Look for it in its stream "
            + "before you send it again.");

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
        catch (Exception problem) when (JetStreamErrors.IsFromNats(problem))
        {
            LogProblem(problem);
            throw new SendProblemException(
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
            var limit = jetStream.Connection.ServerInfo!.MaxPayload.ToString("N0", CultureInfo.InvariantCulture);
            throw NotStored(
                $"The message is too large. This NATS server allows {limit} bytes, counting the headers. Nothing was sent.");
        }
        catch (Exception problem) when (JetStreamErrors.IsFromNats(problem))
        {
            LogProblem(problem);
            throw NotConfirmed();
        }
    }

    [LoggerMessage(LogLevel.Warning, "NATS didn't answer while Redeliver sent a message")]
    private partial void LogProblem(Exception problem);
}

public sealed record StoredPlace(string Stream, long Sequence);
