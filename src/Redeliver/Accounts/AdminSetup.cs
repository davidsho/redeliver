using Microsoft.EntityFrameworkCore;

namespace Redeliver.Accounts;

/// <summary>Creates the first Admin, for someone who has the setup code from the log.</summary>
public sealed class AdminSetup(UsableDatabase database, SetupCodeIssuer setupCode)
{
    public async Task<bool> IsNeededAsync(CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        return !await HasAdminAsync(context, cancellationToken);
    }

    public async Task CreateFirstAdminAsync(
        string code, string username, string password, CallerAttempt callerAttempt, CancellationToken cancellationToken)
    {
        Usernames.Validate(username);
        Passwords.ValidateNew(password);

        await using var context = await database.OpenAsync(cancellationToken);
        var attempt = new AuditEntry
        {
            Action = AuditAction.SetUp,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username)
        };
        context.Add(attempt);
        callerAttempt.CountsAsFailed = true;
        await context.SaveChangesAsync(cancellationToken);

        // Only one at a time, because two requests could otherwise both find that there is no Admin.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.WaitForTurnAsync("setup", cancellationToken);
        if (await HasAdminAsync(context, cancellationToken))
        {
            attempt.Result = AuditResult.Refused;
        }
        else if (!setupCode.IsCurrent(code))
        {
            attempt.Result = AuditResult.Failed;
        }
        else
        {
            attempt.Result = AuditResult.Succeeded;
            context.Add(new User
            {
                Username = username,
                NormalisedUsername = attempt.NormalisedUsername,
                PasswordHash = Passwords.Hash(password),
                Role = Role.Admin
            });
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        ValidateSucceeded(attempt.Result);
        callerAttempt.CountsAsFailed = false;
    }

    private static Task<bool> HasAdminAsync(RedeliverDbContext context, CancellationToken cancellationToken) =>
        context.Users.AnyAsync(user => user.Role == Role.Admin, cancellationToken);

    private static void ValidateSucceeded(AuditResult result)
    {
        if (result == AuditResult.Refused)
        {
            throw new RefusedException(StatusCodes.Status409Conflict, "Redeliver already has an Admin. Sign in instead.");
        }

        if (result == AuditResult.Failed)
        {
            throw new RefusedException(
                StatusCodes.Status403Forbidden,
                "That isn't the current setup code. Redeliver logs a new one each time it starts, so use the latest.");
        }
    }
}
