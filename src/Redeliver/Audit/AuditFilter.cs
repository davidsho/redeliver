using Redeliver.Accounts;

namespace Redeliver.Audit;

/// <summary>
/// Which entries to list. Anything left out or empty matches every entry. A username finds what that user did and what
/// was done to their account, and one that no user has finds nothing, because the list doesn't show those. Until isn't
/// included, so that one range can end where the next begins.
/// </summary>
/// <remarks>Action is text because ASP.NET Core would accept only "SignIn", and the list says "signIn".</remarks>
public sealed record AuditFilter(string? Username, string? Action, DateTimeOffset? From, DateTimeOffset? Until)
{
    public IQueryable<AuditEntry> Apply(IQueryable<AuditEntry> entries, IQueryable<User> users)
    {
        ValidateUsername();
        var action = ReadAction();
        if (!string.IsNullOrEmpty(Username))
        {
            var normalised = Usernames.Normalise(Username);
            entries = entries.Where(entry => users.Any(user => user.NormalisedUsername == normalised
                && (user.NormalisedUsername == entry.NormalisedUsername || user.Username == entry.AffectedUsername)));
        }

        if (action is not null)
        {
            entries = entries.Where(entry => entry.Action == action);
        }

        if (From is not null)
        {
            var from = From.Value.ToUniversalTime();
            entries = entries.Where(entry => entry.At >= from);
        }

        if (Until is not null)
        {
            var until = Until.Value.ToUniversalTime();
            entries = entries.Where(entry => entry.At < until);
        }

        return entries;
    }

    private void ValidateUsername()
    {
        // PostgreSQL refuses it in text, which would look like a problem with the database.
        if (Username?.Contains('\0') == true)
        {
            throw new RefusedException(StatusCodes.Status400BadRequest, "A filter can't contain a null character.");
        }
    }

    /// <summary>
    /// Returns null for any action. Accepts only the names, because Enum.Parse also takes numbers and lists.
    /// </summary>
    private AuditAction? ReadAction()
    {
        var actions = Enum.GetValues<AuditAction>()
            .Where(action => action.ToString().Equals(Action, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (!string.IsNullOrEmpty(Action) && actions.Count == 0)
        {
            throw new RefusedException(StatusCodes.Status400BadRequest, "There is no such action.");
        }

        return actions.Count == 0 ? null : actions[0];
    }
}
