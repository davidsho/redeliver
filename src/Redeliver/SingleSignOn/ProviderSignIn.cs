using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;

namespace Redeliver.SingleSignOn;

/// <summary>
/// Gives someone whom the identity provider has recognised a session of Redeliver's own, with the role that the provider
/// gives them now. The first time, it also creates their user.
/// </summary>
public sealed class ProviderSignIn(UsableDatabase database, IdentityProvider provider)
{
    /// <summary>Redeliver learns of a changed role, or of someone who has left, only when they sign in again.</summary>
    private static readonly TimeSpan LongestSession = TimeSpan.FromHours(8);

    /// <summary>
    /// Returns the new session's token. Everything it changes is in the database, so it is saved together with its audit
    /// entry.
    /// </summary>
    public async Task<string> SignInAsync(
        ProviderAccount account, CallerAttempt callerAttempt, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.WaitForTurnAsync(UserManagement.Turn, cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(
            found => found.Issuer == account.Issuer && found.Subject == account.Subject, cancellationToken);
        var role = provider.FindRole(account.RoleValues);
        var problem = FindProblem(user, role, account);

        callerAttempt.CountsAsFailed = true;
        if (problem is not null)
        {
            await RefuseAsync(context, user, problem.Value, account, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            throw new SignInProblemException(problem.Value);
        }

        var token = await StartSessionAsync(context, user, role!.Value, account, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        callerAttempt.CountsAsFailed = false;
        return token;
    }

    private static SignInProblem? FindProblem(User? user, Role? role, ProviderAccount account) =>
        (user, role) switch
        {
            ({ IsDisabled: true }, _) => SignInProblem.UserDisabled,
            (_, not null) => null,
            _ => account.AreRoleValuesLeftOut ? SignInProblem.GroupsLeftOut : SignInProblem.NoRole
        };

    private static async Task<string> StartSessionAsync(
        RedeliverDbContext context, User? existing, Role role, ProviderAccount account, CancellationToken cancellationToken)
    {
        var user = existing ?? await AddUserAsync(context, role, account, cancellationToken);
        var detail = existing is null ? $"New user. Role: {role}" : DescribeChange(existing.Role, role);
        user.Role = role;
        context.Add(Describe(user.Username, user.NormalisedUsername, AuditResult.Succeeded, detail));
        await Sessions.DeleteEndedAsync(context, cancellationToken);
        var token = Sessions.Start(context, user, endsAt: DateTimeOffset.UtcNow + LongestSession);
        await context.SaveChangesAsync(cancellationToken);
        return token;
    }

    /// <summary>Someone who has lost their role loses the sessions they still have too.</summary>
    private static async Task RefuseAsync(
        RedeliverDbContext context, User? user, SignInProblem problem, ProviderAccount account, CancellationToken cancellationToken)
    {
        if (user is not null)
        {
            await context.Sessions.Where(session => session.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);
        }

        var detail = problem switch
        {
            SignInProblem.UserDisabled => null,
            SignInProblem.GroupsLeftOut => $"The identity provider left out the groups of \"{account.Name}\"",
            _ => $"The identity provider gives \"{account.Name}\" no role"
        };
        // No user has an empty username, so someone without a user is never mistaken for one with the same name.
        context.Add(Describe(user?.Username ?? account.Name, user?.NormalisedUsername ?? "", AuditResult.Refused, detail));
        await context.SaveChangesAsync(cancellationToken);
    }

    private static async Task<User> AddUserAsync(
        RedeliverDbContext context, Role role, ProviderAccount account, CancellationToken cancellationToken)
    {
        var taken = await context.Users.Select(user => user.NormalisedUsername).ToHashSetAsync(cancellationToken);
        var username = Enumerable.Range(1, int.MaxValue)
            .Select(number => number == 1 ? account.Name : $"{account.Name}-{number}")
            .First(candidate => !taken.Contains(Usernames.Normalise(candidate)));
        var user = new User
        {
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            Issuer = account.Issuer,
            Subject = account.Subject,
            Role = role
        };
        context.Add(user);
        return user;
    }

    private static string? DescribeChange(Role previous, Role role) =>
        previous == role ? null : $"Role: {previous} to {role}";

    private static AuditEntry Describe(string username, string normalisedUsername, AuditResult result, string? detail) =>
        new()
        {
            Action = AuditAction.SignIn,
            Username = username,
            NormalisedUsername = normalisedUsername,
            Result = result,
            Detail = detail
        };
}
