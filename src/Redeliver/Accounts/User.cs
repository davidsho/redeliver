namespace Redeliver.Accounts;

public sealed class User
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Username { get; init; }

    /// <summary>What makes a username unique, from <see cref="Usernames.Normalise"/>.</summary>
    public required string NormalisedUsername { get; init; }

    /// <summary>Null for someone who uses single sign-on, so that no password matches.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>
    /// The identity provider's address, for someone who uses single sign-on. Together with <see cref="Subject"/> it is the
    /// provider's own ID for them, which unlike their name never changes or belongs to someone else.
    /// </summary>
    public string? Issuer { get; init; }

    public string? Subject { get; init; }

    public bool UsesSingleSignOn => Subject is not null;

    /// <summary>For someone who uses single sign-on, what the provider said when they last signed in.</summary>
    public required Role Role { get; set; }

    /// <summary>Can't sign in, and has no sessions.</summary>
    public bool IsDisabled { get; set; }

    /// <summary>An Admin chose the password, so the user may do nothing else until they have changed it.</summary>
    public bool MustChangePassword { get; set; }
}
