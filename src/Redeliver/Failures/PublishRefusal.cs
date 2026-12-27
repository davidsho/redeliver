using NATS.Client.Core;

namespace Redeliver.Failures;

/// <summary>
/// Notices if NATS doesn't let Redeliver's user publish to a subject. NATS then drops the message, and the client reports
/// it only as an event. Watches until it is disposed.
/// </summary>
public sealed class PublishRefusal : IDisposable
{
    private readonly TaskCompletionSource _refused = new();
    private readonly INatsConnection _nats;
    private readonly string _subject;

    public PublishRefusal(INatsConnection nats, string subject)
    {
        _nats = nats;
        _subject = subject;
        _nats.ServerError += NoteAsync;
    }

    /// <summary>Returns whether NATS has refused, or does so within this time.</summary>
    public async Task<bool> WaitAsync(TimeSpan time) =>
        await Task.WhenAny(_refused.Task, Task.Delay(time)) == _refused.Task;

    public void Dispose() => _nats.ServerError -= NoteAsync;

    private ValueTask NoteAsync(object? sender, NatsServerErrorEventArgs error)
    {
        if (error.Kind == NatsServerErrorKind.PermissionsViolation
            && error.Error.Contains($"\"{_subject}\"", StringComparison.Ordinal))
        {
            _refused.TrySetResult();
        }

        return ValueTask.CompletedTask;
    }
}
