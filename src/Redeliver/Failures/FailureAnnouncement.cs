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

    /// <summary>The most NATS allows in a stream or consumer name. Its IDs are shorter.</summary>
    private const int LongestName = 255;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    [JsonIgnore]
    public FailureKind Kind => Type == TerminatedType ? FailureKind.Terminated : FailureKind.DeliveryLimit;

    /// <summary>
    /// Returns null if NATS can't have sent it, because any client can publish to these subjects. Otherwise one that
    /// can't be looked up or saved would stop capture each time NATS sent it again.
    /// </summary>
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

        return announcement is { Sequence: > 0 } && IsName(announcement.Stream) && IsName(announcement.Consumer)
            && IsName(announcement.Id)
            ? announcement
            : null;
    }

    /// <summary>Follows NATS's own rules for the names of streams and consumers, which its IDs also meet.</summary>
    private static bool IsName(string text) =>
        text.Length is > 0 and <= LongestName
        && !text.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || ".*>/\\".Contains(character));
}
