using NATS.Client.Core;

namespace Redeliver;

/// <summary>Tells apart the errors that Redeliver expects from NATS, by the codes that JetStream gives them.</summary>
public static class JetStreamErrors
{
    public const int MessageNotFound = 10037;
    public const int StreamNotFound = 10059;

    /// <summary>The client reports a request that got no answer as cancelled.</summary>
    internal static bool IsFromNats(Exception problem) => problem is NatsException or OperationCanceledException;
}
