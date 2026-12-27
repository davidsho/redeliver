using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;

namespace Redeliver.Accounts;

/// <summary>
/// While there is no Admin, logs a code at each start that lets whoever can read the log create one. The code is kept
/// only in memory, so it stops working when the app stops.
/// </summary>
public sealed partial class SetupCodeIssuer(UsableDatabase database, ILogger<SetupCodeIssuer> logger) : BackgroundService
{
    private static readonly TimeSpan TimeBetweenTries = TimeSpan.FromSeconds(1);

    /// <summary>Without the letters and digits that are easily mistaken for each other.</summary>
    private const string Characters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    private const int Length = 24;

    private volatile string? _code;

    public bool IsCurrent(string code) =>
        _code is { } current
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(current));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeBetweenTries);
        while (!await TryIssueAsync(stoppingToken))
        {
            await timer.WaitForNextTickAsync(stoppingToken);
        }
    }

    /// <summary>Returns false if the database can't be used yet.</summary>
    private async Task<bool> TryIssueAsync(CancellationToken cancellationToken)
    {
        var succeeded = false;
        try
        {
            await using var context = await database.OpenAsync(cancellationToken);
            if (await context.Users.AnyAsync(user => user.Role == Role.Admin, cancellationToken))
            {
                LogHasAdmin();
            }
            else
            {
                _code = RandomNumberGenerator.GetString(Characters, Length);
                LogCode(_code);
            }

            succeeded = true;
        }
        catch (Exception problem) when (problem is RefusedException || DatabaseCheck.IsFromPostgres(problem))
        {
            // DatabaseCheck logs why, and this tries again.
        }

        return succeeded;
    }

    [LoggerMessage(LogLevel.Information, "Redeliver has an Admin")]
    private partial void LogHasAdmin();

    [LoggerMessage(LogLevel.Information, "There is no Admin yet. Open Redeliver and create one with this one-time setup code: {Code}")]
    private partial void LogCode(string code);
}
