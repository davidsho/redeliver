using System.Net;
using System.Net.Sockets;

namespace Redeliver.Accounts;

/// <summary>
/// Limits the sign-ins and setups that one address can try. They take turns, so that however many it sends, others wait
/// for only one of them. After too many failures it is refused for a while. This is kept in memory, because only one
/// copy of Redeliver runs, and so that refusing costs almost nothing. A restart forgets it.
/// </summary>
public sealed partial class CallerLimit(TimeProvider time, ILogger<CallerLimit> logger)
{
    private const int FailuresAllowed = 20;

    /// <summary>One caller usually has a whole network of this size to itself.</summary>
    private const int IPv6NetworkBytes = 8;

    private static readonly TimeSpan TimeFailuresCount = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan TimeBetweenSweeps = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Caller> _callers = [];
    private DateTimeOffset _sweptAt;

    public async Task<T> TakeTurnAsync<T>(
        IPAddress? address, Func<CallerAttempt, Task<T>> tryAsync, CancellationToken cancellationToken)
    {
        var caller = Join(NameOf(address));
        try
        {
            await caller.Turn.WaitAsync(cancellationToken);
            try
            {
                ValidateNotRefused(caller);
                return await TryAsync(caller, tryAsync);
            }
            finally
            {
                caller.Turn.Release();
            }
        }
        finally
        {
            Leave(caller);
        }
    }

    private async Task<T> TryAsync<T>(Caller caller, Func<CallerAttempt, Task<T>> tryAsync)
    {
        var attempt = new CallerAttempt();
        try
        {
            return await tryAsync(attempt);
        }
        finally
        {
            if (attempt.CountsAsFailed)
            {
                AddFailure(caller);
            }
        }
    }

    private Caller Join(string name)
    {
        lock (_lock)
        {
            if (!_callers.TryGetValue(name, out var caller))
            {
                caller = new Caller(name);
                _callers.Add(name, caller);
            }

            caller.Requests++;
            return caller;
        }
    }

    private void Leave(Caller caller)
    {
        lock (_lock)
        {
            caller.Requests--;
            if (caller.CanBeForgotten)
            {
                _callers.Remove(caller.Name);
            }
        }
    }

    private void AddFailure(Caller caller)
    {
        var now = time.GetUtcNow();
        var startsBeingRefused = false;
        lock (_lock)
        {
            caller.Failures.Add(now);
            if (_sweptAt <= now - TimeBetweenSweeps)
            {
                _sweptAt = now;
                ForgetOldFailures(now);
            }

            // Failures stop counting one by one, so an address that never stops trying is refused again and again.
            // Logging that at most once in this time keeps it from filling the log.
            if (caller.Failures.Count >= FailuresAllowed && !(caller.LoggedAt > now - TimeFailuresCount))
            {
                caller.LoggedAt = now;
                startsBeingRefused = true;
            }
        }

        if (startsBeingRefused)
        {
            LogRefusing(caller.Name, FailuresAllowed, TimeFailuresCount.TotalMinutes);
        }
    }

    /// <summary>Nothing else forgets the addresses that never come back. Call it while holding the lock.</summary>
    private void ForgetOldFailures(DateTimeOffset now)
    {
        // A dictionary allows removing entries while going through it.
        foreach (var caller in _callers.Values)
        {
            caller.Failures.RemoveAll(at => at <= now - TimeFailuresCount);
            if (caller.CanBeForgotten)
            {
                _callers.Remove(caller.Name);
            }
        }
    }

    private void ValidateNotRefused(Caller caller)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            caller.Failures.RemoveAll(at => at <= now - TimeFailuresCount);
            if (caller.Failures.Count >= FailuresAllowed)
            {
                var minutes = Math.Ceiling((caller.Failures[0] + TimeFailuresCount - now).TotalMinutes);
                throw new RefusedException(
                    StatusCodes.Status429TooManyRequests,
                    $"Too many failed attempts from your network address. Try again in {minutes} {(minutes == 1 ? "minute" : "minutes")}.");
            }
        }
    }

    private static string NameOf(IPAddress? address)
    {
        // An IPv4 caller has an IPv6 address when the server listens on both, and all of those are in one network.
        var actual = address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
        return actual switch
        {
            null => "an unknown address",
            { AddressFamily: AddressFamily.InterNetworkV6 } => NameOfNetwork(actual),
            _ => actual.ToString()
        };
    }

    private static string NameOfNetwork(IPAddress address)
    {
        var network = address.GetAddressBytes();
        Array.Clear(network, IPv6NetworkBytes, network.Length - IPv6NetworkBytes);
        return $"{new IPAddress(network)}/{IPv6NetworkBytes * 8}";
    }

    [LoggerMessage(
        LogLevel.Warning,
        "Refusing sign-ins and setups from {Address}, because {Failures} attempts from it failed within {Minutes} minutes")]
    private partial void LogRefusing(string address, int failures, double minutes);

    private sealed class Caller(string name)
    {
        public string Name { get; } = name;

        public SemaphoreSlim Turn { get; } = new(1);

        /// <summary>How many are waiting for their turn or having it.</summary>
        public int Requests { get; set; }

        /// <summary>When each happened, oldest first.</summary>
        public List<DateTimeOffset> Failures { get; } = [];

        public DateTimeOffset? LoggedAt { get; set; }

        public bool CanBeForgotten => Requests == 0 && Failures.Count == 0;
    }
}

/// <summary>What an attempt tells <see cref="CallerLimit"/> about its result.</summary>
public sealed class CallerAttempt
{
    /// <summary>
    /// Set before the attempt is recorded, and cleared if it succeeds. So whatever adds to the audit log without
    /// succeeding counts, even if the caller stops waiting for the answer. The one exception is the right password of
    /// someone who must use single sign-on.
    /// </summary>
    public bool CountsAsFailed { get; set; }
}
