using System.Globalization;
using System.Text.Json.Serialization;

namespace Redeliver.BulkReplays;

/// <summary>
/// A job that replays many failures, one after another. Its items are fixed when it starts. The rest says what someone
/// chose, for people to read later.
/// </summary>
public sealed class BulkReplay
{
    public long Id { get; init; }

    /// <summary>Who started it.</summary>
    public required string Username { get; init; }

    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Who resumed it last, if anyone.</summary>
    public string? ResumedBy { get; init; }

    public DateTimeOffset? ResumedAt { get; init; }

    /// <summary>Who started it, or resumed it last. Each replay is recorded under the name that this has at the time.</summary>
    public string Sender => ResumedBy ?? Username;

    /// <summary>What the sender did.</summary>
    public string SenderAction => ResumedBy is null ? "started" : "resumed";

    /// <summary>Null while it runs.</summary>
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>The most messages it may send in a second.</summary>
    public required int Rate { get; init; }

    public string? Stream { get; init; }

    public string? Consumer { get; init; }

    public string? Subject { get; init; }

    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? Until { get; init; }

    public BulkReplayState State { get; init; }

    /// <summary>Why it was interrupted, if it was.</summary>
    public string? Problem { get; init; }

    /// <summary>How many items it has.</summary>
    public required int Total { get; init; }

    public ICollection<BulkReplayItem> Items { get; init; } = [];

    /// <summary>What was chosen, in words, for the audit log.</summary>
    public string Describe()
    {
        var filters = new[]
        {
            ("stream", Stream), ("consumer", Consumer), ("subject", Subject), ("from", Format(From)), ("until", Format(Until))
        };
        var chosen = filters.Where(filter => filter.Item2 is not null).Select(filter => $"{filter.Item1} {filter.Item2}").ToList();
        var filter = chosen.Count == 0 ? "every open failure" : $"open failures with {string.Join(", ", chosen)}";
        return string.Create(CultureInfo.InvariantCulture, $"{Total:N0} to send, at most {Rate} a second: {filter}");
    }

    private static string? Format(DateTimeOffset? time) =>
        time?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
}

/// <summary>One failure of a job, at the version it had when the job started.</summary>
public sealed class BulkReplayItem
{
    public long BulkReplayId { get; init; }

    /// <summary>The oldest failure is first.</summary>
    public required int Position { get; init; }

    /// <summary>The failure can be deleted before the job is.</summary>
    public required long FailureId { get; init; }

    public required int Version { get; init; }

    public BulkReplayOutcome Outcome { get; init; }

    /// <summary>Why it wasn't sent or confirmed, or what else someone has to know about it.</summary>
    public string? Detail { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<BulkReplayState>))]
public enum BulkReplayState
{
    [JsonStringEnumMemberName("running")]
    Running,

    [JsonStringEnumMemberName("finished")]
    Finished,

    [JsonStringEnumMemberName("cancelled")]
    Cancelled,

    /// <summary>It stopped before the end, though nobody cancelled it.</summary>
    [JsonStringEnumMemberName("interrupted")]
    Interrupted
}

[JsonConverter(typeof(JsonStringEnumConverter<BulkReplayOutcome>))]
public enum BulkReplayOutcome
{
    [JsonStringEnumMemberName("waiting")]
    Waiting,

    /// <summary>JetStream confirmed it.</summary>
    [JsonStringEnumMemberName("sent")]
    Sent,

    /// <summary>JetStream didn't confirm it, so it may or may not have been stored.</summary>
    [JsonStringEnumMemberName("failed")]
    Failed,

    /// <summary>It wasn't tried, because the failure had changed or expired.</summary>
    [JsonStringEnumMemberName("skipped")]
    Skipped
}
