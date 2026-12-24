namespace Redeliver.Tests.Integration.Support;

/// <summary>The real time, plus what a test has let pass.</summary>
public sealed class MovableClock : TimeProvider
{
    private TimeSpan _passed;

    public void Advance(TimeSpan time) => _passed += time;

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _passed;
}
