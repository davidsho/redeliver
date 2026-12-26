using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Redeliver.Copies;

/// <summary>
/// The copies in NATS. Each is a mirror, which keeps the messages that a work-queue or interest stream removes. What
/// that does to the stream it copies is in docs/keep-a-copy.md.
/// </summary>
public sealed class StreamCopies(NatsJSContext jetStream, CopySettings settings)
{
    private const string Prefix = "REDELIVER_COPY_";

    /// <summary>Marks a copy as Redeliver's, because it deletes those it no longer needs.</summary>
    private const string OwnerKey = "redeliver.copy";

    /// <summary>Where NATS says which mirror one of its own consumers is for.</summary>
    private const string MirrorKey = "_nats.mirror.stream";

    public static string NameOf(string stream) => Prefix + stream;

    public static bool IsCopy(string? stream) => stream?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>Whether NATS made this consumer to fill a mirror. It hands messages to nobody else.</summary>
    public static bool FillsMirror(ConsumerConfig consumer) => MirrorOf(consumer) is not null;

    /// <summary>Returns null if there is no such stream.</summary>
    public async Task<INatsJSStream?> FindStreamAsync(string name, CancellationToken cancellationToken)
    {
        INatsJSStream? stream = null;
        try
        {
            stream = StreamName.IsPossible(name)
                ? await jetStream.GetStreamAsync(name, cancellationToken: cancellationToken)
                : null;
        }
        catch (NatsJSApiException problem) when (problem.Error.ErrCode == JetStreamErrors.StreamNotFound)
        {
            // The caller decides what that means.
        }

        return stream;
    }

    /// <summary>Returns null if there is no copy, or if a stream with its name isn't Redeliver's.</summary>
    public async Task<INatsJSStream?> FindCopyAsync(string stream, CancellationToken cancellationToken)
    {
        var found = await FindStreamAsync(NameOf(stream), cancellationToken);
        return found is not null && IsOwn(found.Info.Config) ? found : null;
    }

    /// <summary>Returns the names of the streams that Redeliver has a copy of.</summary>
    public async Task<IReadOnlyList<string>> ListCopiedAsync(CancellationToken cancellationToken)
    {
        var names = new List<string>();
        await foreach (var name in jetStream.ListStreamNamesAsync(cancellationToken: cancellationToken))
        {
            names.Add(name);
        }

        // Out of time between two pages, the client ends the list early without saying so.
        cancellationToken.ThrowIfCancellationRequested();
        var copied = new List<string>();
        foreach (var name in names.Where(IsCopy).Select(name => name[Prefix.Length..]))
        {
            if (await FindCopyAsync(name, cancellationToken) is not null)
            {
                copied.Add(name);
            }
        }

        return copied;
    }

    /// <summary>Creates the copy if there is none, or gives it the limits that are set now.</summary>
    public async Task<INatsJSStream> PrepareAsync(string stream, CancellationToken cancellationToken)
    {
        var existing = await FindStreamAsync(NameOf(stream), cancellationToken);
        if (existing is not null && !IsOwn(existing.Info.Config))
        {
            throw new CopyProblemException(
                $"There is already a stream {NameOf(stream)} that isn't Redeliver's, so {stream} isn't copied.");
        }

        if (existing is null)
        {
            existing = await jetStream.CreateStreamAsync(Describe(stream), cancellationToken);
        }
        else if (existing.Info.Config.MaxAge != settings.Retention || existing.Info.Config.MaxBytes != settings.MaxBytes)
        {
            // Changes only what Redeliver decides, so that an administrator can, for example, add replicas.
            existing = await jetStream.UpdateStreamAsync(
                existing.Info.Config with { MaxAge = settings.Retention, MaxBytes = settings.MaxBytes }, cancellationToken);
        }

        return existing;
    }

    public async Task DeleteAsync(string stream, CancellationToken cancellationToken) =>
        await jetStream.DeleteStreamAsync(NameOf(stream), cancellationToken);

    /// <summary>
    /// How many messages the stream can't remove yet because its copy hasn't confirmed them. Returns null while NATS has
    /// no consumer for the copy, when messages can be removed without being copied.
    /// </summary>
    public async Task<long?> CountHeldAsync(string stream, CancellationToken cancellationToken)
    {
        long? held = null;
        await foreach (var consumer in jetStream.ListConsumersAsync(stream, cancellationToken))
        {
            if (MirrorOf(consumer.Info.Config) == NameOf(stream))
            {
                held = (long)consumer.Info.NumPending + consumer.Info.NumAckPending;
            }
        }

        return held;
    }

    private static string? MirrorOf(ConsumerConfig consumer) =>
        consumer.Metadata?.TryGetValue(MirrorKey, out var mirror) == true ? mirror : null;

    private static bool IsOwn(StreamConfig config) =>
        config.Metadata?.ContainsKey(OwnerKey) == true && config.Mirror is not null
        && config.Name == NameOf(config.Mirror.Name);

    private StreamConfig Describe(string stream) => new()
    {
        Name = NameOf(stream),
        Description = $"Redeliver's copy of {stream}, for reading messages that {stream} has removed",
        Mirror = new StreamSource { Name = stream },
        MaxAge = settings.Retention,
        MaxBytes = settings.MaxBytes,
        // If the copy refused new messages instead, the user's stream would hold every one of them.
        Discard = StreamConfigDiscard.Old,
        Metadata = new Dictionary<string, string> { [OwnerKey] = "true" }
    };
}
