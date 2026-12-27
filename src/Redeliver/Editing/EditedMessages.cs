using NATS.Client.JetStream.Models;

using Redeliver.Accounts;
using Redeliver.Failures;
using Redeliver.Streams;

namespace Redeliver.Editing;

/// <summary>
/// Sends what a Publisher writes: a message's copy with their changes, or a new one. An original is never touched.
/// </summary>
public sealed class EditedMessages(
    UsableDatabase database,
    FailureSettings settings,
    AccountStreams streams,
    AllowedSubjects allowed,
    MessageSender sender,
    RecordedSends sends)
{
    public async Task<Draft> StartFromFailureAsync(long id, CancellationToken cancellationToken) =>
        (await FindFailedAsync(id, cancellationToken)).ToDraft(allowed);

    public async Task<Draft> StartFromStreamAsync(string stream, long sequence, CancellationToken cancellationToken) =>
        Describe(await streams.ReadMessageAsync(stream, sequence, cancellationToken)).ToDraft(allowed);

    public Draft StartNew() => MessageToEdit.Empty.ToDraft(allowed);

    public async Task<SendResult> SendFromFailureAsync(
        long id, FailureCopyRequest request, string username, CancellationToken cancellationToken)
    {
        var copy = (await FindFailedAsync(id, cancellationToken)).Apply(request.Message);
        var attempt = new AuditEntry
        {
            Action = AuditAction.SendEditedCopy,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            FailureId = id,
            Subject = copy.Subject
        };
        return await sends.SendForFailureAsync(attempt, request.Version, () => SendAsync(copy), cancellationToken);
    }

    public async Task<SendResult> SendFromStreamAsync(
        string stream, long sequence, StoredCopyRequest request, string username, CancellationToken cancellationToken)
    {
        var original = await streams.ReadMessageAsync(stream, sequence, cancellationToken);
        ValidateSameMessage(original, request.StoredAt);
        var copy = Describe(original).Apply(request.Message);
        var attempt = new AuditEntry
        {
            Action = AuditAction.SendEditedCopy,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            OriginalStream = stream,
            OriginalSequence = sequence,
            Subject = copy.Subject
        };
        return await sends.SendAsync(attempt, () => SendAsync(copy), cancellationToken);
    }

    public async Task<SendResult> SendNewAsync(MessageEdit request, string username, CancellationToken cancellationToken)
    {
        var message = MessageToEdit.Empty.Apply(request);
        var attempt = new AuditEntry
        {
            Action = AuditAction.SendNewMessage,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            Subject = message.Subject
        };
        return await sends.SendAsync(attempt, () => SendAsync(message), cancellationToken);
    }

    private async Task<MessageToEdit> FindFailedAsync(long id, CancellationToken cancellationToken)
    {
        var failure = await KeptFailures.FindAsync(id, database, settings, cancellationToken);
        return new MessageToEdit(
            failure.Subject ?? throw KeptFailures.MessageNotAvailable(), failure.Headers, failure.Body ?? []);
    }

    private static MessageToEdit Describe(StoredMessage message) =>
        new(message.Subject, StreamEndpoints.ReadHeaders(message), message.Data.ToArray());

    /// <summary>A stream that was created again reuses the sequences, and the parts left alone would be another message's.</summary>
    private static void ValidateSameMessage(StoredMessage message, DateTimeOffset storedAt)
    {
        if (message.Time != storedAt)
        {
            throw new RefusedException(
                StatusCodes.Status409Conflict,
                "The stream has been created again, and this is another message now. Nothing was sent.");
        }
    }

    private async Task<StoredPlace?> SendAsync(EditedMessage message)
    {
        allowed.ValidateAllowed(message.Subject);
        return await sender.SendAsSeenAsync(
            message.Subject, message.BuildHeaders(), message.Body, message.WithoutStream);
    }
}

/// <summary>Version is that of the failure the user saw.</summary>
public sealed record FailureCopyRequest(int Version, MessageEdit Message);

/// <summary>StoredAt is when the message that the user saw was stored.</summary>
public sealed record StoredCopyRequest(DateTimeOffset StoredAt, MessageEdit Message);
