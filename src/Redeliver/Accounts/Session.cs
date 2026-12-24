namespace Redeliver.Accounts;

public sealed class Session
{
    /// <summary>The browser has the token itself. Its hash can't be used to sign in.</summary>
    public required byte[] TokenHash { get; init; }

    public Guid UserId { get; init; }

    public User? User { get; init; }

    public required DateTimeOffset LastUsedAt { get; init; }
}
