namespace Redeliver.Accounts;

public sealed class User
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Username { get; init; }

    /// <summary>What makes a username unique, from <see cref="Usernames.Normalise"/>.</summary>
    public required string NormalisedUsername { get; init; }

    public required string PasswordHash { get; init; }

    public required Role Role { get; init; }
}
