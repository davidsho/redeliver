using System.Net.Sockets;

using Npgsql;

namespace Redeliver;

/// <summary>Asks PostgreSQL, each time, whether it answers and holds a database this version can use.</summary>
public sealed partial class DatabaseCheck(NpgsqlDataSource database, ILogger<DatabaseCheck> logger)
{
    private const int OldestSupportedVersion = 16;

    /// <summary>As long as NATS gets, because the page waits for both.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(2);

    private string? _loggedProblem;

    public async Task<DatabaseStatus> RunAsync(CancellationToken cancellationToken)
    {
        Exception? problem = null;
        DatabaseStatus status;
        try
        {
            // Stops waiting rather than cancelling. To cancel, Npgsql first asks the server to, which takes it 30
            // seconds or more when the server has frozen.
            status = await ReadStatusAsync().WaitAsync(TimeToAnswer, cancellationToken);
        }
        catch (Exception caught) when (IsFromPostgres(caught) || caught is TimeoutException)
        {
            problem = caught is TimeoutException
                ? new TimeoutException($"PostgreSQL didn't answer within {TimeToAnswer.TotalSeconds} seconds.", caught)
                : caught;
            status = new DatabaseStatus(DatabaseState.NotAvailable, ServerVersion: null);
        }

        LogIfChanged(problem, status);
        return status;
    }

    /// <summary>Npgsql lets the socket's own errors through when a connection is dropped while it opens.</summary>
    internal static bool IsFromPostgres(Exception problem) =>
        problem is NpgsqlException or SocketException or IOException;

    private async Task<DatabaseStatus> ReadStatusAsync()
    {
        await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
        var server = connection.PostgreSqlVersion;
        var state = DatabaseState.TooOld;
        if (server.Major >= OldestSupportedVersion)
        {
            state = StateOf(await DatabaseSchema.ReadVersionAsync(connection, CancellationToken.None));
        }

        return new DatabaseStatus(state, server.ToString());
    }

    private static DatabaseState StateOf(int schemaVersion) => schemaVersion.CompareTo(DatabaseSchema.LatestVersion) switch
    {
        < 0 => DatabaseState.Preparing,
        0 => DatabaseState.Connected,
        > 0 => DatabaseState.PreparedByNewerRedeliver
    };

    /// <summary>This runs every few seconds, so a problem is logged when it starts or changes, not each time.</summary>
    private void LogIfChanged(Exception? problem, DatabaseStatus status)
    {
        var usable = status.State is DatabaseState.Connected or DatabaseState.Preparing;
        var description = usable ? null : $"{status}: {problem?.Message}";
        if (description is not null && description != _loggedProblem)
        {
            LogProblem(problem, status.State, status.ServerVersion);
        }

        _loggedProblem = description;
    }

    [LoggerMessage(LogLevel.Warning, "Redeliver can't use its database: {State} (PostgreSQL version: {ServerVersion})")]
    private partial void LogProblem(Exception? problem, DatabaseState state, string? serverVersion);
}
