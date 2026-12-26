using Redeliver.Accounts;

namespace Redeliver.Failures;

/// <summary>Replays failures, each at most once for what its user saw.</summary>
public sealed class Replays(
    UsableDatabase database, FailureSettings settings, ReplaySender sender, RecordedSends sends)
{
    public async Task<SendResult> ReplayAsync(
        long id, int version, string username, CancellationToken cancellationToken)
    {
        var failure = await KeptFailures.FindAsync(id, database, settings, cancellationToken);
        var subject = failure.Subject ?? throw KeptFailures.MessageNotAvailable();
        var attempt = new AuditEntry
        {
            Action = AuditAction.Replay,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            FailureId = id,
            Subject = subject
        };
        return await sends.SendForFailureAsync(attempt, version, SendAsync, cancellationToken);

        async Task<StoredReplay> SendAsync() =>
            await sender.SendAsync(
                subject, ReplayHeaders.Build(ReplayHeaders.Read(failure.Headers)), failure.Body ?? []);
    }
}

/// <summary>Version is that of the failure the user saw.</summary>
public sealed record ReplayRequest(int Version);
