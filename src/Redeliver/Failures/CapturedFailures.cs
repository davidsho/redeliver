using System.Collections.Concurrent;

namespace Redeliver.Failures;

/// <summary>
/// Counts the failures captured since the app started, and when the last one was, for each consumer that has had any.
/// </summary>
public sealed class CapturedFailures(TimeProvider clock)
{
    private readonly ConcurrentDictionary<(string Stream, string Consumer), (int Count, DateTimeOffset LastAt)> _captured =
        new();

    public IReadOnlyList<ConsumerCaptures> Read() =>
    [
        .. _captured.Select(each =>
            new ConsumerCaptures(each.Key.Stream, each.Key.Consumer, each.Value.Count, each.Value.LastAt))
    ];

    public void Add(string stream, string consumer)
    {
        var now = clock.GetUtcNow();
        _captured.AddOrUpdate((stream, consumer), (1, now), (_, earlier) => (earlier.Count + 1, now));
    }
}

/// <summary>How many failures of a consumer were captured, and when the last one was.</summary>
public sealed record ConsumerCaptures(string Stream, string Consumer, int Count, DateTimeOffset LastAt);
