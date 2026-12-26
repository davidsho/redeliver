using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

using Redeliver.Copies;

namespace Redeliver.Failures;

/// <summary>
/// Reads the message a failure is about, by its sequence, which doesn't affect the stream's consumers. If the stream no
/// longer has it, its copy may, because a copy has the same sequences.
/// </summary>
public sealed class OriginalMessages(StreamCopies copies)
{
    /// <summary>Returns null if the message is gone.</summary>
    public async Task<StoredMessage?> FindAsync(FailureAnnouncement failure, CancellationToken cancellationToken)
    {
        var stream = await copies.FindStreamAsync(failure.Stream, cancellationToken);
        var original = stream is null ? null : await ReadAsync(stream, failure, cancellationToken);
        // Asked after reading the message, in case the stream was replaced in between.
        var created = (await copies.FindStreamAsync(failure.Stream, cancellationToken))?.Info.Created;
        // A stream created after the failure is a different one that reuses the name, and its messages reuse the
        // sequences.
        return original is not null && created <= failure.Timestamp
            ? original
            : await FindCopiedAsync(failure, created, cancellationToken);
    }

    private async Task<StoredMessage?> FindCopiedAsync(
        FailureAnnouncement failure, DateTimeOffset? streamCreated, CancellationToken cancellationToken)
    {
        var copy = await copies.FindCopyAsync(failure.Stream, cancellationToken);
        // Both from the stream there is now, or both from the one before it. An announcement doesn't say which stream it
        // is from, so this can be wrong if the stream was created again twice, or created again and then deleted, before
        // the failure was saved. The README says so.
        var isSameStream = copy is not null
            && (streamCreated is null || copy.Info.Created >= streamCreated == failure.Timestamp >= streamCreated);
        return isSameStream ? await ReadAsync(copy!, failure, cancellationToken) : null;
    }

    private static async Task<StoredMessage?> ReadAsync(
        INatsJSStream stream, FailureAnnouncement failure, CancellationToken cancellationToken)
    {
        StoredMessage? message = null;
        try
        {
            var found = await stream.GetAsync(
                new StreamMsgGetRequest { Seq = (ulong)failure.Sequence }, cancellationToken);
            message = found.Message;
        }
        catch (NatsJSApiException problem) when (
            problem.Error.ErrCode is JetStreamErrors.MessageNotFound or JetStreamErrors.StreamNotFound)
        {
            // Gone from this stream.
        }

        return message;
    }
}
