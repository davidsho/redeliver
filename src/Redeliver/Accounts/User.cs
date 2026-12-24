namespace Redeliver.Accounts;

public sealed class User
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Username { get; init; }

    /// <summary>What makes a username unique, from <see cref="Usernames.Normalise"/>.</summary>
    public required string NormalisedUsername { get; init; }

    public required string PasswordHash { get; set; }

    public required Role Role { get; set; }

    /// <summary>Can't sign in, and has no sessions.</summary>
    public bool IsDisabled { get; set; }

    /// <summary>An Admin chose the password, so the user may do nothing else until they have changed it.</summary>
    public bool MustChangePassword { get; set; }
}
