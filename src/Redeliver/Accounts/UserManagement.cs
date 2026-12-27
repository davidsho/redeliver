using Microsoft.EntityFrameworkCore;

using Redeliver.SingleSignOn;

namespace Redeliver.Accounts;

/// <summary>
/// Lets an Admin add and change users. Each change is saved together with its audit entry, so neither exists without the
/// other. Users are disabled rather than deleted, so that the audit log still makes sense.
/// </summary>
public sealed class UserManagement(UsableDatabase database, SingleSignOnSettings singleSignOn)
{
    /// <summary>
    /// Whatever changes a user, or depends on one not changing meanwhile, waits for this turn. There is one for all
    /// users, because whether an Admin is the last depends on the others.
    /// </summary>
    public const string Turn = "users";

    public async Task<List<ListedUser>> ListAsync(CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        return await context.Users
            .OrderBy(user => user.NormalisedUsername)
            .Select(user => new ListedUser(
                user.Id, user.Username, user.Role, user.IsDisabled, user.MustChangePassword, user.Subject != null))
            .ToListAsync(cancellationToken);
    }

    /// <summary>The password is temporary: the user must change it before doing anything else.</summary>
    public async Task AddAsync(
        string username, Role role, string password, string admin, CancellationToken cancellationToken)
    {
        Usernames.Validate(username);
        ValidateRole(role);
        ValidatePasswordAllowed(role);
        Passwords.ValidateNew(password);

        var user = new User
        {
            Username = username,
            NormalisedUsername = Usernames.Normalise(username),
            PasswordHash = Passwords.Hash(password),
            Role = role,
            MustChangePassword = true
        };
        await using var context = await database.OpenAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.WaitForTurnAsync(Turn, cancellationToken);
        if (await context.Users.AnyAsync(found => found.NormalisedUsername == user.NormalisedUsername, cancellationToken))
        {
            throw new RefusedException(
                StatusCodes.Status409Conflict, "There is already a user with this name. Upper and lower case count as the same.");
        }

        context.Add(user);
        context.Add(Describe(AuditAction.AddUser, user, admin, $"Role: {role}"));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task ChangeRoleAsync(Guid id, Role role, string admin, CancellationToken cancellationToken)
    {
        ValidateRole(role);
        return ChangeAsync(id, AuditAction.ChangeRole, user => user.Role = role, admin, cancellationToken);
    }

    /// <summary>The new password is temporary, as for a new user.</summary>
    public Task ResetPasswordAsync(Guid id, string password, string admin, CancellationToken cancellationToken)
    {
        Passwords.ValidateNew(password);
        var hash = Passwords.Hash(password);
        return ChangeAsync(
            id,
            AuditAction.ResetPassword,
            user =>
            {
                user.PasswordHash = hash;
                user.MustChangePassword = true;
            },
            admin,
            cancellationToken);
    }

    public Task DisableAsync(Guid id, string admin, CancellationToken cancellationToken) =>
        ChangeAsync(id, AuditAction.DisableUser, user => user.IsDisabled = true, admin, cancellationToken);

    public Task EnableAsync(Guid id, string admin, CancellationToken cancellationToken) =>
        ChangeAsync(id, AuditAction.EnableUser, user => user.IsDisabled = false, admin, cancellationToken);

    /// <summary>Saves nothing if the user was like that already.</summary>
    private async Task ChangeAsync(
        Guid id, AuditAction action, Action<User> change, string admin, CancellationToken cancellationToken)
    {
        await using var context = await database.OpenAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await context.WaitForTurnAsync(Turn, cancellationToken);
        var user = await context.Users.SingleOrDefaultAsync(found => found.Id == id, cancellationToken)
            ?? throw new RefusedException(StatusCodes.Status404NotFound, "There is no such user.");
        ValidateManagedHere(user, action);
        var previousRole = user.Role;
        change(user);
        if (context.ChangeTracker.HasChanges())
        {
            await ValidateAdminRemainsAsync(context, user, cancellationToken);
            if (action is AuditAction.DisableUser or AuditAction.ResetPassword
                || (action == AuditAction.ChangeRole && !singleSignOn.AllowsPassword(user.Role)))
            {
                await context.Sessions.Where(session => session.UserId == id).ExecuteDeleteAsync(cancellationToken);
            }

            var detail = user.Role == previousRole ? null : $"{previousRole} to {user.Role}";
            context.Add(Describe(action, user, admin, detail));
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private static AuditEntry Describe(AuditAction action, User user, string admin, string? detail) =>
        new()
        {
            Action = action,
            Username = admin,
            NormalisedUsername = Usernames.Normalise(admin),
            AffectedUsername = user.Username,
            Result = AuditResult.Succeeded,
            Detail = detail
        };

    /// <summary>At their next sign-in, the provider's role would replace one that is given here.</summary>
    private static void ValidateManagedHere(User user, AuditAction action)
    {
        if (user.UsesSingleSignOn && action is (AuditAction.ChangeRole or AuditAction.ResetPassword))
        {
            throw new RefusedException(
                StatusCodes.Status409Conflict,
                "This user signs in through the identity provider, so change their role or password there.");
        }
    }

    /// <summary>Someone added here could otherwise never sign in.</summary>
    private void ValidatePasswordAllowed(Role role)
    {
        if (!singleSignOn.AllowsPassword(role))
        {
            throw new RefusedException(
                StatusCodes.Status409Conflict,
                "While single sign-on is on, only Admins can use a password, so you can add only Admins.");
        }
    }

    /// <summary>JSON can hold a number that is no role.</summary>
    private static void ValidateRole(Role role)
    {
        if (!Enum.IsDefined(role))
        {
            throw new RefusedException(StatusCodes.Status400BadRequest, "Choose one of the roles.");
        }
    }

    /// <summary>
    /// Counts only Admins with a password, because the provider can take the role away from the others at any time.
    /// </summary>
    private static async Task ValidateAdminRemainsAsync(
        RedeliverDbContext context, User changed, CancellationToken cancellationToken)
    {
        var isEnabledAdmin = changed.Role == Role.Admin && !changed.IsDisabled;
        if (!isEnabledAdmin && !await context.Users.AnyAsync(
            user => user.Id != changed.Id && user.Role == Role.Admin && !user.IsDisabled && user.PasswordHash != null,
            cancellationToken))
        {
            throw new RefusedException(
                StatusCodes.Status409Conflict,
                "This is the only Admin who can sign in with a password. Make someone else with a password an Admin first.");
        }
    }
}

public sealed record ListedUser(
    Guid Id, string Username, Role Role, bool IsDisabled, bool MustChangePassword, bool UsesSingleSignOn);

public sealed record AddUserRequest(string Username, Role Role, string Password);

public sealed record ChangeRoleRequest(Role Role);

public sealed record ResetPasswordRequest(string Password);
