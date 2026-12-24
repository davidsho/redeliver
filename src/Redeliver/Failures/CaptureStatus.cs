using System.Text.Json.Serialization;

namespace Redeliver.Failures;

/// <summary>Whether new failures are being captured. The stream is the one in the way, if there is one.</summary>
public sealed record CaptureStatus(CaptureState State, string? Stream = null);

[JsonConverter(typeof(JsonStringEnumConverter<CaptureState>))]
public enum CaptureState
{
    [JsonStringEnumMemberName("starting")]
    Starting,

    [JsonStringEnumMemberName("running")]
    Running,

    /// <summary>Something went wrong. Redeliver keeps trying, and its log says why.</summary>
    [JsonStringEnumMemberName("notRunning")]
    NotRunning,

    /// <summary>Another stream already records failure announcements, and NATS allows only one to.</summary>
    [JsonStringEnumMemberName("blockedByStream")]
    BlockedByStream
}
