using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Redeliver.Failures;

/// <summary>Reads the message a failure is about, by its sequence, which doesn't affect the stream's consumers.</summary>
public sealed class OriginalMessages(NatsJSContext jetStream)
{
    private const int MessageNotFound = 10037;
    private const int StreamNotFound = 10059;

    /// <summary>Returns null if the message is gone.</summary>
    public async Task<StoredMessage?> FindAsync(FailureAnnouncement failure, CancellationToken cancellationToken)
    {
        StoredMessage? original = null;
        try
        {
            var stream = await jetStream.GetStreamAsync(failure.Stream, cancellationToken: cancellationToken);
            var found = await stream.GetAsync(
                new StreamMsgGetRequest { Seq = (ulong)failure.Sequence }, cancellationToken);
            // A stream created after the failure is a different one that reuses the name, and its messages reuse the
            // sequences. Asked after reading the message, in case the stream was replaced in between.
            await stream.RefreshAsync(cancellationToken);
            if (stream.Info.Created <= failure.Timestamp)
            {
                original = found.Message;
            }
        }
        catch (NatsJSApiException problem) when (problem.Error.ErrCode is MessageNotFound or StreamNotFound)
        {
            // Gone, so there is nothing to copy.
        }

        return original;
    }
}
