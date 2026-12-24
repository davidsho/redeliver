using System.Text.Json.Serialization;

namespace Redeliver.Failures;

/// <summary>A message that one consumer gave up on, with a copy of the message if it still existed.</summary>
public sealed class Failure
{
    public long Id { get; init; }

    /// <summary>NATS gives each announcement its own ID, so one that arrives twice is saved once.</summary>
    public required string AnnouncementId { get; init; }

    public required FailureKind Kind { get; init; }

    public required string Stream { get; init; }

    public required string Consumer { get; init; }

    public required long Sequence { get; init; }

    public required long Deliveries { get; init; }

    /// <summary>What the service gave as the reason when it terminated the message, if anything.</summary>
    public required string? Reason { get; init; }

    public required DateTimeOffset AnnouncedAt { get; init; }

    /// <summary>
    /// Null, like the headers and body, if the message was gone before it could be copied. The announcement doesn't
    /// hold them.
    /// </summary>
    public string? Subject { get; init; }

    /// <summary>As NATS sent them, so that repeated headers and their order are kept. Null if there were none.</summary>
    public byte[]? Headers { get; init; }

    public byte[]? Body { get; init; }

    public FailureStatus Status { get; init; }

    /// <summary>Rises with every change, so that a change based on an earlier one can be refused.</summary>
    public int Version { get; init; }
}

/// <summary>What has been done about a failure.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FailureStatus>))]
public enum FailureStatus
{
    [JsonStringEnumMemberName("open")]
    Open,

    [JsonStringEnumMemberName("replayed")]
    Replayed,

    [JsonStringEnumMemberName("discarded")]
    Discarded
}

[JsonConverter(typeof(JsonStringEnumConverter<FailureKind>))]
public enum FailureKind
{
    [JsonStringEnumMemberName("deliveryLimit")]
    DeliveryLimit,

    [JsonStringEnumMemberName("terminated")]
    Terminated
}
