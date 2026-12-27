using System.Collections.Concurrent;

namespace Redeliver.Failures;

/// <summary>Counts the failures captured since the app started, for each consumer that has had any.</summary>
public sealed class CapturedFailures
{
    private readonly ConcurrentDictionary<(string Stream, string Consumer), int> _counts = new();

    public IEnumerable<ConsumerFailures> Counts =>
        _counts.Select(count => new ConsumerFailures(count.Key.Stream, count.Key.Consumer, count.Value));

    public void Add(string stream, string consumer) =>
        _counts.AddOrUpdate((stream, consumer), 1, (_, count) => count + 1);
}
