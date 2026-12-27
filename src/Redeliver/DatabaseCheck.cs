using System.Net.Sockets;

using Microsoft.EntityFrameworkCore;

using Npgsql;

namespace Redeliver;

/// <summary>
/// Asks PostgreSQL whether it answers and holds a database this version can use. Callers that ask at the same time
/// share one check, and so one connection, however many pages are open.
/// </summary>
public sealed class DatabaseCheck
{
    private const int OldestSupportedVersion = 16;

    /// <summary>As long as NATS gets, because the page waits for both.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(2);

    private readonly Lock _lock = new();
    private readonly IDbContextFactory<RedeliverDbContext> _contexts;
    private readonly SharedQuestion<DatabaseStatus> _question;
    private readonly ServerLog _log;

    private Task<DatabaseStatus>? _check;

    public DatabaseCheck(
        IDbContextFactory<RedeliverDbContext> contexts, TimeProvider clock, ILogger<DatabaseCheck> logger)
    {
        _contexts = contexts;
        _question = new SharedQuestion<DatabaseStatus>(ReadStatusAsync);
        _log = new ServerLog("PostgreSQL", clock, logger);
    }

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
            // again each time would use up the connections.
            status = await _question.AskAsync().WaitAsync(TimeToAnswer);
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
        await using var context = await _contexts.CreateDbContextAsync(CancellationToken.None);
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
