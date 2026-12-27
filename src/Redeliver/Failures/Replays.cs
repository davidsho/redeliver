using Redeliver.Accounts;

namespace Redeliver.Failures;

/// <summary>
/// Replays failures, each at most once for what its user saw. A bulk replay sends each of its failures through this too.
/// </summary>
public sealed class Replays(
    UsableDatabase database, FailureSettings settings, MessageSender sender, RecordedSends sends)
{
    public async Task<SendResult> ReplayAsync(
        long id, int version, string username, CancellationToken cancellationToken, long? bulkReplayId = null)
    {
        var failure = await KeptFailures.FindAsync(id, database, settings, cancellationToken);
        var subject = failure.Subject ?? throw KeptFailures.MessageNotAvailable();
        var attempt = new AuditEntry
        {
            Action = AuditAction.Replay,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            FailureId = id,
            BulkReplayId = bulkReplayId,
            Subject = subject
        };
        return await sends.SendForFailureAsync(attempt, version, SendAsync, cancellationToken);

        async Task<StoredPlace?> SendAsync() =>
            await sender.SendAsync(
                subject, SentHeaders.Build(SentHeaders.Read(failure.Headers)), failure.Body ?? []);
    }
}

/// <summary>Version is that of the failure the user saw.</summary>
public sealed record ReplayRequest(int Version);
