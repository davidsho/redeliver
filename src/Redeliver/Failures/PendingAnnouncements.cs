using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Redeliver.Failures;

/// <summary>
/// A stream that holds NATS's failure announcements until Redeliver has saved them, so that none are missed while
/// Redeliver or its database is down. Apart from this stream, its consumer and any copies an administrator turns on,
/// nothing in the account is changed.
/// </summary>
public sealed class PendingAnnouncements(NatsJSContext jetStream, FailureSettings settings)
{
    public const string Name = "REDELIVER_FAILURES";

    private const string ConsumerName = "redeliver";
    private const int SubjectsOverlap = 10065;

    /// <summary>
    /// How long NATS waits before it sends an announcement again that Redeliver took but didn't acknowledge, because
    /// it stopped or lost its database.
    /// </summary>
    private static readonly TimeSpan TimeToAcknowledge = TimeSpan.FromSeconds(10);

    private static readonly string[] Subjects =
    [
        "$JS.EVENT.ADVISORY.CONSUMER.MAX_DELIVERIES.>",
        "$JS.EVENT.ADVISORY.CONSUMER.MSG_TERMINATED.>"
    ];

    /// <summary>Creates the stream and its consumer if they aren't there, and returns the consumer.</summary>
    public async Task<INatsJSConsumer> PrepareAsync(CancellationToken cancellationToken)
    {
        var existing = await FindAsync(cancellationToken);
        if (existing is null)
        {
            await CreateAsync(cancellationToken);
        }
        else
        {
            await UpdateAsync(existing.Config, cancellationToken);
        }

        return await jetStream.CreateOrUpdateConsumerAsync(
            Name, new ConsumerConfig(ConsumerName) { AckWait = TimeToAcknowledge }, cancellationToken);
    }

    /// <summary>Returns the sequence of the last failure NATS announced, or 0 if there is none.</summary>
    public async Task<ulong> FindLastAsync(CancellationToken cancellationToken) =>
        (await FindAsync(cancellationToken))?.State.LastSeq ?? 0;

    /// <summary>Whether Redeliver hasn't saved every failure announced up to this sequence.</summary>
    public async Task<bool> HasUnsavedAsync(ulong last, CancellationToken cancellationToken) =>
        await FindAsync(cancellationToken) is { State: { Messages: > 0 } state } && state.FirstSeq <= last;

    private async Task<StreamInfo?> FindAsync(CancellationToken cancellationToken)
    {
        StreamInfo? info = null;
        try
        {
            info = (await jetStream.GetStreamAsync(Name, cancellationToken: cancellationToken)).Info;
        }
        catch (NatsJSApiException problem) when (problem.Error.ErrCode == JetStreamErrors.StreamNotFound)
        {
            // The caller decides what that means.
        }

        return info;
    }

    private async Task CreateAsync(CancellationToken cancellationToken)
    {
        try
        {
            await jetStream.CreateStreamAsync(
                new StreamConfig(Name, Subjects)
                {
                    Description = "Failure announcements that Redeliver hasn't saved yet",
                    // Removes each announcement once it is acknowledged.
                    Retention = StreamConfigRetention.Workqueue,
                    MaxAge = settings.Retention
                },
                cancellationToken);
        }
        catch (NatsJSApiException problem) when (problem.Error.ErrCode == SubjectsOverlap)
        {
            var name = await FindOverlappingAsync(cancellationToken);
            if (name is null)
            {
                // It has just been deleted, so the next try can succeed.
                throw;
            }

            throw new BlockedByStreamException(name);
        }
    }

    /// <summary>Changes only what Redeliver decides, so that an administrator can, for example, add replicas.</summary>
    private async Task UpdateAsync(StreamConfig existing, CancellationToken cancellationToken)
    {
        // A stream with this name that records anything else isn't Redeliver's, so it must be left alone.
        if (existing.Subjects is null || !existing.Subjects.Order().SequenceEqual(Subjects))
        {
            throw new BlockedByStreamException(Name);
        }

        if (existing.MaxAge != settings.Retention)
        {
            await jetStream.UpdateStreamAsync(existing with { MaxAge = settings.Retention }, cancellationToken);
        }
    }

    private async Task<string?> FindOverlappingAsync(CancellationToken cancellationToken)
    {
        var names = new List<string>();
        foreach (var subject in Subjects)
        {
            await foreach (var name in jetStream.ListStreamNamesAsync(subject, cancellationToken))
            {
                names.Add(name);
            }
        }

        return names.FirstOrDefault();
    }
}
