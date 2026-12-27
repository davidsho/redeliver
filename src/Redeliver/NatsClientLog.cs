using System.Net.Sockets;

using NATS.Client.Core;

namespace Redeliver;

/// <summary>
/// Gives the NATS client a log. The client logs an error each time it can't connect, about once a second, and tells
/// nobody else why. So this keeps the reason for <see cref="ConnectionCheck"/> to log once, and passes on each
/// attempt only at the Debug level. It does the same when the client can't send because the connection broke, as
/// happens on each attempt while a server refuses Redeliver's certificate.
/// </summary>
public sealed class NatsClientLog(ILoggerFactory loggers) : ILoggerFactory
{
    /// <summary>What NATS says when it refuses Redeliver's credentials.</summary>
    private const string Refusal = "Authorization Violation";

    private volatile Exception? _connectProblem;

    /// <summary>Why the client last failed to connect, or null if it hasn't failed since this was cleared.</summary>
    public Exception? ConnectProblem => _connectProblem;

    public void ClearConnectProblem() => _connectProblem = null;

    public ILogger CreateLogger(string categoryName) => new ClientLogger(this, loggers.CreateLogger(categoryName));

    public void AddProvider(ILoggerProvider provider) => loggers.AddProvider(provider);

    public void Dispose()
    {
        // The app disposes the loggers it shares with this.
    }

    private sealed class ClientLogger(NatsClientLog log, ILogger logger) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => logger.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => logger.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var isAboutConnecting = eventId == NatsLogEvents.Connection || eventId == NatsLogEvents.Security;
            // The client repeats a refusal, and what it logs about security, as the reason why it couldn't connect.
            var isAttempt = eventId == NatsLogEvents.Security
                || (eventId == NatsLogEvents.Buffer && exception is IOException or SocketException)
                || (isAboutConnecting && (exception is not null || logLevel <= LogLevel.Information))
                || formatter(state, exception).Contains(Refusal, StringComparison.OrdinalIgnoreCase);
            if (isAboutConnecting && exception is not null)
            {
                // With what the client says about it, which names the server.
                log._connectProblem = new NatsException(formatter(state, exception), exception);
            }

            var level = isAttempt && logLevel > LogLevel.Debug ? LogLevel.Debug : logLevel;
            logger.Log(level, eventId, state, exception, formatter);
        }
    }
}
