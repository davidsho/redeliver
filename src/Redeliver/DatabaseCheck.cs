using System.Diagnostics;
using System.Net.Sockets;

using Microsoft.EntityFrameworkCore;

using Npgsql;

namespace Redeliver;

/// <summary>
/// Asks PostgreSQL whether it answers and holds a database this version can use. Callers that ask at the same time
/// share one check, and so one connection, however many pages are open.
/// </summary>
public sealed class DatabaseCheck(
    IDbContextFactory<RedeliverDbContext> contexts, TimeProvider clock, ILogger<DatabaseCheck> logger)
{
    private const int OldestSupportedVersion = 16;

    /// <summary>As long as NATS gets, because the page waits for both.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Asks on a new connection after this long, because the network may have lost the old one without closing it.
    /// </summary>
    private static readonly TimeSpan TimeToAskAgain = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private readonly ServerLog _log = new("PostgreSQL", clock, logger);

    private Task<DatabaseStatus>? _check;

    // Only CheckAsync uses these. They need no lock, because RunAsync never starts a check until the last one ends.
    private Task<DatabaseStatus>? _question;
    private long _askedAt;

    public Task<DatabaseStatus> RunAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_check is null or { IsCompleted: true })
            {
                _check = CheckAsync();
            }

            return _check.WaitAsync(cancellationToken);
        }
    }

    private async Task<DatabaseStatus> CheckAsync()
    {
        Exception? problem = null;
        DatabaseStatus status;
        try
        {
            // Stops waiting rather than cancelling. To cancel, Npgsql first asks the server to, which takes it 30
            // seconds or more when the server has frozen. The next checks wait for the same question, because asking
            // again each time would use up the connections. If a question fails after its check has given up, nothing
            // sees the error, which is harmless: the next check asks again, and logs what it finds.
            if (_question is null or { IsCompleted: true } || Stopwatch.GetElapsedTime(_askedAt) > TimeToAskAgain)
            {
                _askedAt = Stopwatch.GetTimestamp();
                _question = ReadStatusAsync();
            }

            status = await _question.WaitAsync(TimeToAnswer);
        }
        catch (Exception caught) when (IsFromPostgres(caught))
        {
            problem = caught is TimeoutException
                ? new TimeoutException($"PostgreSQL didn't answer within {TimeToAnswer.TotalSeconds} seconds.", caught)
                : caught;
            status = new DatabaseStatus(DatabaseState.NotAvailable, ServerVersion: null);
        }

        Report(problem, status);
        return status;
    }

    /// <summary>
    /// Npgsql lets the socket's own errors through when a connection is dropped while it opens, and EF Core wraps
    /// errors that might go away by themselves, and those that happen while saving.
    /// </summary>
    internal static bool IsFromPostgres(Exception problem) =>
        problem is NpgsqlException or SocketException or IOException or TimeoutException
        || (problem is InvalidOperationException or DbUpdateException
            && problem.InnerException is { } cause && IsFromPostgres(cause));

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

    private void Report(Exception? problem, DatabaseStatus status)
    {
        if (status.State is DatabaseState.Connected or DatabaseState.Preparing)
        {
            _log.ReportUsable();
        }
        else
        {
            var isAvailable = status.State != DatabaseState.NotAvailable;
            _log.ReportProblem(
                isAvailable ? $"{status.State} (its version is {status.ServerVersion})" : status.State.ToString(),
                problem,
                mayBeStarting: !isAvailable);
        }
    }
}
