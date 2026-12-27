using System.Globalization;

using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Redeliver.Streams;

namespace Redeliver.Failures;

/// <summary>
/// Sends a replay, an edited copy or a new message, and finds out whether JetStream stored it. If no stream stores the
/// subject, it finds out whether anybody was listening.
/// </summary>
public sealed partial class MessageSender(NatsJSContext jetStream, ILogger<MessageSender> logger)
{
    private static readonly TimeSpan TimeToFindStreams = TimeSpan.FromSeconds(3);

    /// <summary>The client also has a limit, but it doesn't count the time it waits for a connection.</summary>
    private static readonly TimeSpan TimeToConfirm = TimeSpan.FromSeconds(6);

    /// <summary>The client reports a refusal in the background, so it can come after the answer to a later request.</summary>
    private static readonly TimeSpan TimeToReportRefusal = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Returns where the message was stored. Takes no cancellation, because a user who closes the page part way would
    /// leave nobody knowing the result.
    /// </summary>
    public async Task<StoredPlace> SendAsync(string subject, NatsHeaders? headers, byte[] body)
    {
        ValidateNotReserved(subject);
        var streams = await FindStreamsAsync(subject);
        ValidateNotOwn(streams);
        ValidateAnyStream(streams);

        return await StoreAsync(subject, headers, body);
    }

    /// <summary>
    /// Does the same, but only if whether a stream stores the subject is still as the user saw it. If they saw that none
    /// does, this returns null once NATS has passed the message on to whoever is listening, and fails if nobody is.
    /// </summary>
    public async Task<StoredPlace?> SendAsSeenAsync(string subject, NatsHeaders? headers, byte[] body, bool withoutStream)
    {
        ValidateNotReserved(subject);
        var streams = await FindStreamsAsync(subject);
        ValidateNotOwn(streams);
        ValidateAsSeen(streams, withoutStream);

        StoredPlace? stored = null;
        if (withoutStream)
        {
            await PassOnAsync(subject, headers, body);
        }
        else
        {
            stored = await StoreAsync(subject, headers, body);
        }

        return stored;
    }

    /// <summary>A plain message to one of these can change key-value data, or streams themselves.</summary>
    public static void ValidateNotReserved(string subject)
    {
        if (subject.StartsWith('$') || subject.StartsWith("_INBOX.", StringComparison.Ordinal))
        {
            throw NotAllowed($"NATS uses {subject} itself");
        }
    }

    private static void ValidateNotOwn(List<string> streams)
    {
        if (streams.Find(AccountStreams.IsOwn) is { } own)
        {
            throw NotAllowed($"Redeliver's own stream, {own}, stores this subject");
        }
    }

    private static void ValidateAnyStream(List<string> streams)
    {
        if (streams.Count == 0)
        {
            throw NotStored("No stream stores this subject, so nothing was sent.");
        }
    }

    private static void ValidateAsSeen(List<string> streams, bool withoutStream)
    {
        if (withoutStream != (streams.Count == 0))
        {
            var change = withoutStream
                ? $"The stream {streams[0]} has this subject now"
                : "No stream stores this subject now";
            throw new SendProblemException(
                AuditResult.Failed,
                StatusCodes.Status412PreconditionFailed,
                $"{change}, so nothing was sent. Check again who would receive the message.");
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

    private static SendProblemException MaybeSent() =>
        new(
            AuditResult.Unconfirmed,
            StatusCodes.Status504GatewayTimeout,
            "NATS didn't answer, so the message may or may not have been sent.");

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

    private async Task<StoredPlace> StoreAsync(string subject, NatsHeaders? headers, byte[] body)
    {
        var answer = await PublishAsync(subject, headers, body);
        ValidateStored(answer);
        return new StoredPlace(answer.Stream!, (long)answer.Seq);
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
            throw TooLarge();
        }
        catch (Exception problem) when (JetStreamErrors.IsFromNats(problem))
        {
            LogProblem(problem);
            throw NotConfirmed();
        }
    }

    /// <summary>
    /// Sends the message as a request, because NATS answers one at once if nobody is listening. It answers in order, so
    /// if the ping is answered first, somebody was. Any other answer comes from a service, and is ignored.
    /// </summary>
    private async Task PassOnAsync(string subject, NatsHeaders? headers, byte[] body)
    {
        var nats = jetStream.Connection;
        var refusal = new TaskCompletionSource();
        nats.ServerError += NoteRefusalAsync;
        using var timeout = new CancellationTokenSource(TimeToConfirm);
        try
        {
            var before = nats.ServerInfo!;
            await using var answers = await nats.CreateRequestSubAsync<byte[], byte[]>(
                subject, body, headers, cancellationToken: timeout.Token);
            await nats.PingAsync(timeout.Token);
            ValidateSameConnection(before, nats.ServerInfo!);
            ValidateListening(subject, !(answers.Msgs.TryRead(out var answer) && answer.HasNoResponders));
            await Task.WhenAny(refusal.Task, Task.Delay(TimeToReportRefusal, timeout.Token));
        }
        catch (NatsPayloadTooLargeException)
        {
            throw TooLarge();
        }
        catch (Exception problem) when (JetStreamErrors.IsFromNats(problem))
        {
            LogProblem(problem);
            throw MaybeSent();
        }
        finally
        {
            nats.ServerError -= NoteRefusalAsync;
        }

        ValidatePermitted(subject, !refusal.Task.IsCompleted);

        ValueTask NoteRefusalAsync(object? sender, NatsServerErrorEventArgs error)
        {
            if (error.Kind == NatsServerErrorKind.PermissionsViolation
                && error.Error.Contains($"\"{subject}\"", StringComparison.Ordinal))
            {
                refusal.TrySetResult();
            }

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The client reconnects by itself, and the message can have been lost with the connection before.</summary>
    private static void ValidateSameConnection(INatsServerInfo before, INatsServerInfo after)
    {
        if (before.Id != after.Id || before.ClientId != after.ClientId)
        {
            throw MaybeSent();
        }
    }

    private static void ValidateListening(string subject, bool isAnyoneListening)
    {
        if (!isAnyoneListening)
        {
            throw new SendProblemException(
                AuditResult.NobodyListening,
                StatusCodes.Status422UnprocessableEntity,
                $"Nobody is listening to {subject}, so nobody received the message.");
        }
    }

    private static void ValidatePermitted(string subject, bool isPermitted)
    {
        if (!isPermitted)
        {
            throw NotStored($"NATS doesn't let Redeliver's user publish to {subject}, so nothing was sent.");
        }
    }

    /// <summary>The client checks this before it sends anything.</summary>
    private SendProblemException TooLarge()
    {
        var limit = jetStream.Connection.ServerInfo!.MaxPayload.ToString("N0", CultureInfo.InvariantCulture);
        return NotStored(
            $"The message is too large. This NATS server allows {limit} bytes, counting the headers. Nothing was sent.");
    }

    [LoggerMessage(LogLevel.Warning, "NATS didn't answer while Redeliver sent a message")]
    private partial void LogProblem(Exception problem);
}

public sealed record StoredPlace(string Stream, long Sequence);
