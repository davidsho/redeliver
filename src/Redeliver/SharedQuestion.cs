using System.Diagnostics;

namespace Redeliver;

/// <summary>
/// A question to the database that callers share while it waits for its answer, so that a slow database isn't asked more
/// and more. After a while it is asked again on a new connection, because the network may have lost the old one without
/// closing it.
/// </summary>
internal sealed class SharedQuestion<T>(Func<Task<T>> ask)
{
    private static readonly TimeSpan TimeToAskAgain = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();

    private Task<T>? _answer;
    private long _askedAt;

    /// <summary>
    /// If this fails after its callers have given up, nothing sees the error, which is harmless: the next one asks again.
    /// </summary>
    public Task<T> AskAsync()
    {
        lock (_lock)
        {
            if (_answer is null or { IsCompleted: true } || Stopwatch.GetElapsedTime(_askedAt) > TimeToAskAgain)
            {
                _askedAt = Stopwatch.GetTimestamp();
                _answer = ask();
            }

            return _answer;
        }
    }
}
