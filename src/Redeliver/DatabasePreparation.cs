using Npgsql;

namespace Redeliver;

/// <summary>
/// Prepares the database as soon as it can be used, however long after the app starts that is. It is separate from
/// the check because a check has 2 seconds, and preparing a large database can take longer.
/// </summary>
public sealed partial class DatabasePreparation(
    NpgsqlDataSource database, DatabaseCheck check, ILogger<DatabasePreparation> logger) : BackgroundService
{
    private static readonly TimeSpan TimeBetweenChecks = TimeSpan.FromSeconds(2);

    private string? _loggedProblem;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeBetweenChecks);
        do
        {
            if ((await check.RunAsync(stoppingToken)).State == DatabaseState.Preparing)
            {
                await PrepareAsync(stoppingToken);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PrepareAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            await DatabaseSchema.PrepareAsync(connection, cancellationToken);
            LogPrepared(DatabaseSchema.LatestVersion);
            _loggedProblem = null;
        }
        catch (Exception problem) when (DatabaseCheck.IsFromPostgres(problem))
        {
            if (problem.Message != _loggedProblem)
            {
                LogProblem(problem);
            }

            _loggedProblem = problem.Message;
        }
    }

    [LoggerMessage(LogLevel.Information, "The database is ready, at version {Version}")]
    private partial void LogPrepared(int version);

    [LoggerMessage(LogLevel.Error, "Redeliver couldn't prepare its database, and keeps trying")]
    private partial void LogProblem(Exception problem);
}
