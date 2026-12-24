using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;

namespace Redeliver.Accounts;

/// <summary>Signs users in and out, and finds who a session belongs to.</summary>
public sealed class Sessions(UsableDatabase database)
{
    private const int FailuresAllowed = 5;

    private static readonly TimeSpan TimeFailuresCount = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan LongestUnused = TimeSpan.FromHours(8);

    /// <summary>Returns the new session's token and its user.</summary>
    public async Task<(string Token, User User)> SignInAsync(
        string username, string password, CancellationToken cancellationToken)
    {
        Usernames.Validate(username);
        Passwords.ValidateLength(password);

        await using var context = await database.OpenAsync(cancellationToken);
        var attempt = await RecordSignInAttemptAsync(context, username, cancellationToken);
        ValidateNotRefused(attempt.Result);

        var user = await context.Users.SingleOrDefaultAsync(
            found => found.NormalisedUsername == attempt.NormalisedUsername, cancellationToken);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        attempt.Result = AuditResult.Failed;
        if (await Passwords.MatchesAsync(user?.PasswordHash, password, cancellationToken))
        {
            attempt.Result = AuditResult.Succeeded;
            context.Add(new Session { TokenHash = Hash(token), User = user, LastUsedAt = DateTimeOffset.UtcNow });
        }

        // Nobody can use the ones that have ended, and nothing else removes them. This comes before the new session is
        // saved, so that a failure here can't leave one behind that nobody has the token for.
        var oldest = DateTimeOffset.UtcNow - LongestUnused;
        await context.Sessions.Where(session => session.LastUsedAt <= oldest).ExecuteDeleteAsync(cancellationToken);

        await context.SaveChangesAsync(cancellationToken);
        ValidateMatched(attempt.Result);
        return (token, user!);
    }

    /// <summary>
    /// Returns the session's user, or null if it has ended. Starts its 8 hours again unless the request is automatic.
    /// </summary>
    public async Task<User?> UseAsync(string token, bool isAutomatic, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        var hash = Hash(token);
        var now = DateTimeOffset.UtcNow;
        var sessions = context.Sessions.Where(
            session => session.TokenHash == hash && session.LastUsedAt > now - LongestUnused);
        if (!isAutomatic)
        {
            await sessions.ExecuteUpdateAsync(
                set => set.SetProperty(session => session.LastUsedAt, now), cancellationToken);
        }

        return await sessions.Select(session => session.User).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task SignOutAsync(string token, string username, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        var attempt = new AuditEntry
        {
            Action = AuditAction.SignOut,
            Username = username,
            NormalisedUsername = Usernames.Normalise(username)
        };
        context.Add(attempt);
        await context.SaveChangesAsync(cancellationToken);

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var hash = Hash(token);
        await context.Sessions.Where(session => session.TokenHash == hash).ExecuteDeleteAsync(cancellationToken);
        attempt.Result = AuditResult.Succeeded;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Records the attempt as refused if there have been too many. Attempts for one username take turns, and one whose
    /// result isn't known yet counts as failed, so that sending many at once doesn't allow more guesses.
    /// </summary>
    private static async Task<AuditEntry> RecordSignInAttemptAsync(
        RedeliverDbContext context, string username, CancellationToken cancellationToken)
    {
        var normalised = Usernames.Normalise(username);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.WaitForTurnAsync($"sign-in:{normalised}", cancellationToken);
        var since = DateTimeOffset.UtcNow - TimeFailuresCount;
        var failures = await context.AuditEntries.CountAsync(
            entry => entry.NormalisedUsername == normalised && entry.At > since
                && entry.Action == AuditAction.SignIn
                && (entry.Result == AuditResult.Failed || entry.Result == AuditResult.Unknown),
            cancellationToken);
        var attempt = new AuditEntry
        {
            Action = AuditAction.SignIn,
            Username = username,
            NormalisedUsername = normalised,
            Result = failures < FailuresAllowed ? AuditResult.Unknown : AuditResult.Refused
        };
        context.Add(attempt);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return attempt;
    }

    /// <summary>The token is random and long, so unlike a password it doesn't need a slow hash.</summary>
    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static void ValidateNotRefused(AuditResult result)
    {
        if (result == AuditResult.Refused)
        {
            throw new RefusedException(
                StatusCodes.Status429TooManyRequests,
                $"Too many failed attempts for this username. Try again in {TimeFailuresCount.TotalMinutes} minutes.");
        }
    }

    private static void ValidateMatched(AuditResult result)
    {
        if (result == AuditResult.Failed)
        {
            throw new RefusedException(StatusCodes.Status401Unauthorized, "The username or password is wrong.");
        }
    }
}
