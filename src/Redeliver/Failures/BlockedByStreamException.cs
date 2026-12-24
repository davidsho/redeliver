namespace Redeliver.Failures;

/// <summary>Another stream already records failure announcements, so NATS won't let Redeliver's stream do it too.</summary>
public sealed class BlockedByStreamException(string stream)
    : Exception($"The stream {stream} already records failure announcements.")
{
    public string Stream { get; } = stream;
}
