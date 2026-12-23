using System.Text.Json.Serialization;

namespace Redeliver;

/// <summary>What the page shows about the app's database. The version is null when PostgreSQL doesn't answer.</summary>
public sealed record DatabaseStatus(DatabaseState State, string? ServerVersion);

[JsonConverter(typeof(JsonStringEnumConverter<DatabaseState>))]
public enum DatabaseState
{
    [JsonStringEnumMemberName("notAvailable")]
    NotAvailable,

    [JsonStringEnumMemberName("tooOld")]
    TooOld,

    [JsonStringEnumMemberName("preparedByNewerRedeliver")]
    PreparedByNewerRedeliver,

    [JsonStringEnumMemberName("preparing")]
    Preparing,

    [JsonStringEnumMemberName("connected")]
    Connected
}
