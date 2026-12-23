using System.Text.Json.Serialization;

namespace Redeliver;

/// <summary>What the page shows about NATS. The version is null when NATS isn't connected.</summary>
public sealed record ConnectionStatus(ConnectionState State, string? ServerVersion);

[JsonConverter(typeof(JsonStringEnumConverter<ConnectionState>))]
public enum ConnectionState
{
    [JsonStringEnumMemberName("notConnected")]
    NotConnected,

    [JsonStringEnumMemberName("jetStreamNotAvailable")]
    JetStreamNotAvailable,

    [JsonStringEnumMemberName("connected")]
    Connected
}
