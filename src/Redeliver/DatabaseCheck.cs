using System.Net.Sockets;

using Microsoft.EntityFrameworkCore;

using Npgsql;

namespace Redeliver;

/// <summary>Asks PostgreSQL, each time, whether it answers and holds a database this version can use.</summary>
public sealed partial class DatabaseCheck(
    IDbContextFactory<RedeliverDbContext> contexts, ILogger<DatabaseCheck> logger)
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
        catch (Exception caught) when (IsFromPostgres(caught))
        {
            problem = caught is TimeoutException
                ? new TimeoutException($"PostgreSQL didn't answer within {TimeToAnswer.TotalSeconds} seconds.", caught)
                : caught;
            status = new DatabaseStatus(DatabaseState.NotAvailable, ServerVersion: null);
        }

        LogIfChanged(problem, status);
        return status;
    }

    /// <summary>
    /// Npgsql lets the socket's own errors through when a connection is dropped while it opens, and EF Core wraps
    /// errors that might go away by themselves.
    /// </summary>
    internal static bool IsFromPostgres(Exception problem) =>
        problem is NpgsqlException or SocketException or IOException or TimeoutException
        || (problem is InvalidOperationException { InnerException: { } cause } && IsFromPostgres(cause));

    private async Task<DatabaseStatus> ReadStatusAsync()
    {
        await using var context = await contexts.CreateDbContextAsync(CancellationToken.None);
        // Opened here because EF Core can take a server it can't reach for one with an empty database.
        await context.Database.OpenConnectionAsync(CancellationToken.None);
        var server = ((NpgsqlConnection)context.Database.GetDbConnection()).PostgreSqlVersion;
        var state = DatabaseState.TooOld;
        if (server.Major >= OldestSupportedVersion)
        {
            state = StateOf(
                applied: await context.Database.GetAppliedMigrationsAsync(CancellationToken.None),
                known: context.Database.GetMigrations());
        }

        return new DatabaseStatus(state, server.ToString());
    }

    private static DatabaseState StateOf(IEnumerable<string> applied, IEnumerable<string> known)
    {
        var appliedMigrations = applied.ToHashSet();
        var state = DatabaseState.Connected;
        if (appliedMigrations.Except(known).Any())
        {
            state = DatabaseState.PreparedByNewerRedeliver;
        }
        else if (known.Except(appliedMigrations).Any())
        {
            state = DatabaseState.Preparing;
        }

        return state;
    }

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
