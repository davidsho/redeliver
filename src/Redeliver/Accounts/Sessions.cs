using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;

using Redeliver.SingleSignOn;

namespace Redeliver.Accounts;

/// <summary>Signs users in and out, finds who a session belongs to, and lets them change their password.</summary>
public sealed class Sessions(UsableDatabase database, SingleSignOnSettings singleSignOn)
{
    private const int FailuresAllowed = 5;

    private static readonly TimeSpan TimeFailuresCount = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan LongestUnused = TimeSpan.FromHours(8);

    /// <summary>Returns the new session's token and its user.</summary>
    public async Task<(string Token, User User)> SignInAsync(
        string username, string password, CallerAttempt callerAttempt, CancellationToken cancellationToken)
    {
        Usernames.Validate(username);
        Passwords.ValidateLength(password);

        await using var context = await database.OpenAsync(cancellationToken);
        AuditEntry attempt;
        User? user;
        bool matches;
        // Recorded only once it has its turn, so that one abandoned while it waits doesn't count as a guess.
        using (await Passwords.WaitForTurnAsync(cancellationToken))
        {
            callerAttempt.CountsAsFailed = true;
            attempt = await RecordAttemptAsync(context, AuditAction.SignIn, username, cancellationToken);
            ValidateNotRefused(attempt.Result);
            user = await context.Users.SingleOrDefaultAsync(
                found => found.NormalisedUsername == attempt.NormalisedUsername, cancellationToken);
            matches = Passwords.Matches(user?.PasswordHash, password);
        }

        // Before the new session is saved, so that a failure here can't leave one behind that nobody has the token for.
        await DeleteEndedAsync(context, cancellationToken);

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        attempt.Result = AuditResult.Failed;
        var mustUseSingleSignOn = false;
        if (matches && await IsPasswordUnchangedAsync(context, user!, cancellationToken))
        {
            mustUseSingleSignOn = !singleSignOn.AllowsPassword(user!.Role);
            attempt.Result = user.IsDisabled || mustUseSingleSignOn ? AuditResult.Refused : AuditResult.Succeeded;
            attempt.Detail = mustUseSingleSignOn ? "Must use single sign-on" : null;
        }

        var token = attempt.Result == AuditResult.Succeeded ? Start(context, user!, endsAt: null) : null;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        // Many people at one address may try their password when single sign-on is new, and none of them is guessing.
        callerAttempt.CountsAsFailed = !mustUseSingleSignOn;
        ValidatePasswordAllowed(mustUseSingleSignOn);
        ValidateSignedIn(attempt.Result);
        callerAttempt.CountsAsFailed = false;
        return (token!, user!);
    }

    /// <summary>Adds a session, for the caller to save, and returns its token.</summary>
    public static string Start(RedeliverDbContext context, User user, DateTimeOffset? endsAt)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        context.Add(new Session
        {
            TokenHash = Hash(token),
            User = user,
            LastUsedAt = DateTimeOffset.UtcNow,
            EndsAt = endsAt
        });
        return token;
    }

    /// <summary>Nobody can use the sessions that have ended, and nothing else removes them.</summary>
    public static async Task DeleteEndedAsync(RedeliverDbContext context, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var oldest = now - LongestUnused;
        await context.Sessions.Where(session => session.LastUsedAt <= oldest || session.EndsAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// Ends the sessions of those who could sign in until single sign-on was turned on or off, so that turning it back
    /// doesn't bring them back.
    /// </summary>
    public static async Task DeleteNotAllowedAsync(
        RedeliverDbContext context, SingleSignOnSettings singleSignOn, CancellationToken cancellationToken)
    {
        var allowed = context.Users.Where(singleSignOn.AllowsUser).Select(user => user.Id);
        await context.Sessions.Where(session => !allowed.Contains(session.UserId)).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// Returns the session's user, or null if it has ended. Starts its 8 hours without use again unless the request is automatic.
    /// </summary>
    public async Task<User?> UseAsync(string token, bool isAutomatic, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        var hash = Hash(token);
        var now = DateTimeOffset.UtcNow;
        var sessions = context.Sessions.Where(
            session => session.TokenHash == hash && session.LastUsedAt > now - LongestUnused
                && (session.EndsAt == null || session.EndsAt > now));
        if (!isAutomatic)
        {
            await sessions.ExecuteUpdateAsync(
                set => set.SetProperty(session => session.LastUsedAt, now), cancellationToken);
        }

        // Also checked here, because the sessions that single sign-on ends are deleted only a moment after the app starts.
        return await sessions.Select(session => session.User!).Where(singleSignOn.AllowsUser)
            .SingleOrDefaultAsync(cancellationToken);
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

    /// <summary>Ends the user's other sessions, because someone else may know the old password.</summary>
    public async Task ChangePasswordAsync(
        string token, string username, string currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        Passwords.ValidateLength(currentPassword);
        Passwords.ValidateNew(newPassword);
        ValidateDifferent(currentPassword, newPassword);

        await using var context = await database.OpenAsync(cancellationToken);
        var attempt = await RecordAttemptAsync(context, AuditAction.ChangePassword, username, cancellationToken);
        ValidateNotRefused(attempt.Result);

        var user = await context.Users.SingleAsync(
            found => found.NormalisedUsername == attempt.NormalisedUsername, cancellationToken);
        bool matches;
        using (await Passwords.WaitForTurnAsync(cancellationToken))
        {
            matches = Passwords.Matches(user.PasswordHash, currentPassword);
        }

        var newHash = Passwords.Hash(newPassword);

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        attempt.Result = AuditResult.Failed;
        if (matches && await IsPasswordUnchangedAsync(context, user, cancellationToken))
        {
            // Disabling the user meanwhile ended the session. Whoever had it must not choose the password that works
            // once the user is enabled again.
            var hash = Hash(token);
            var hasSession = await context.Sessions.AnyAsync(session => session.TokenHash == hash, cancellationToken);
            attempt.Result = hasSession ? AuditResult.Succeeded : AuditResult.Refused;
            if (hasSession)
            {
                user.PasswordHash = newHash;
                user.MustChangePassword = false;
                await context.Sessions.Where(session => session.UserId == user.Id && session.TokenHash != hash)
                    .ExecuteDeleteAsync(cancellationToken);
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        ValidatePasswordChanged(attempt.Result);
    }

    /// <summary>
    /// Checking a password takes a moment, in which the user can have been disabled or given another password. This
    /// reads them again, and nobody can change them until the transaction ends.
    /// </summary>
    private static async Task<bool> IsPasswordUnchangedAsync(
        RedeliverDbContext context, User user, CancellationToken cancellationToken)
    {
        var checkedHash = user.PasswordHash;
        await context.WaitForTurnAsync(UserManagement.Turn, cancellationToken);
        await context.Entry(user).ReloadAsync(cancellationToken);
        return user.PasswordHash == checkedHash;
    }

    /// <summary>
    /// Records an attempt that needs the user's password, as refused if too many have failed. Attempts for one username
    /// take turns, and one whose result isn't known yet counts as failed, so that sending many at once doesn't allow
    /// more guesses.
    /// </summary>
    private static async Task<AuditEntry> RecordAttemptAsync(
        RedeliverDbContext context, AuditAction action, string username, CancellationToken cancellationToken)
    {
        var normalised = Usernames.Normalise(username);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.WaitForTurnAsync($"{action}:{normalised}", cancellationToken);
        var since = DateTimeOffset.UtcNow - TimeFailuresCount;
        var failures = await context.AuditEntries.CountAsync(
            entry => entry.NormalisedUsername == normalised && entry.At > since
                && entry.Action == action
                && (entry.Result == AuditResult.Failed || entry.Result == AuditResult.Unknown),
            cancellationToken);
        var attempt = new AuditEntry
        {
            Action = action,
            Username = username,
            NormalisedUsername = normalised,
            AffectedUsername = action == AuditAction.ChangePassword ? username : null,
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

    /// <summary>Only someone who knows the password is told this, because it shows that the user exists.</summary>
    private static void ValidatePasswordAllowed(bool mustUseSingleSignOn)
    {
        if (mustUseSingleSignOn)
        {
            throw new RefusedException(
                StatusCodes.Status403Forbidden, "Only Admins can sign in with a password. Use single sign-on instead.");
        }
    }

    /// <summary>Only someone who knows the password is told that the user is disabled.</summary>
    private static void ValidateSignedIn(AuditResult result)
    {
        if (result == AuditResult.Failed)
        {
            throw new RefusedException(StatusCodes.Status401Unauthorized, "The username or password is wrong.");
        }

        if (result == AuditResult.Refused)
        {
            throw new RefusedException(
                StatusCodes.Status403Forbidden, "This user is disabled. Ask an Admin to enable it.");
        }
    }

    private static void ValidateDifferent(string currentPassword, string newPassword)
    {
        if (currentPassword == newPassword)
        {
            throw new RefusedException(
                StatusCodes.Status400BadRequest, "The new password must be different from the current one.");
        }
    }

    /// <summary>Only 401 tells the page that the session has ended, so a wrong password gets another status.</summary>
    private static void ValidatePasswordChanged(AuditResult result)
    {
        if (result == AuditResult.Failed)
        {
            throw new RefusedException(StatusCodes.Status403Forbidden, "The current password is wrong.");
        }

        if (result == AuditResult.Refused)
        {
            throw new RefusedException(StatusCodes.Status401Unauthorized, "Your session has ended. Sign in again.");
        }
    }
}
