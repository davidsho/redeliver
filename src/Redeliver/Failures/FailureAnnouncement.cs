using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redeliver.Failures;

/// <summary>What NATS publishes when a consumer gives up on a message. It says which message, but doesn't hold it.</summary>
public sealed record FailureAnnouncement(
    string Type,
    string Id,
    DateTimeOffset Timestamp,
    string Stream,
    string Consumer,
    [property: JsonPropertyName("stream_seq")] long Sequence,
    long Deliveries,
    string? Reason = null)
{
    private const string TerminatedType = "io.nats.jetstream.advisory.v1.terminated";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    [JsonIgnore]
    public FailureKind Kind => Type == TerminatedType ? FailureKind.Terminated : FailureKind.DeliveryLimit;

    /// <summary>Returns null if it isn't an announcement, because any client can publish to these subjects.</summary>
    public static FailureAnnouncement? Parse(byte[]? json)
    {
        FailureAnnouncement? announcement = null;
        try
        {
            announcement = JsonSerializer.Deserialize<FailureAnnouncement>(json, Options);
        }
        catch (JsonException)
        {
            // The caller logs it.
        }

        return announcement;
    }
}
