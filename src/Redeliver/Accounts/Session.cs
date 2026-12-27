namespace Redeliver.Accounts;

public sealed class Session
{
    /// <summary>The browser has the token itself. Its hash can't be used to sign in.</summary>
    public required byte[] TokenHash { get; init; }

    public Guid UserId { get; init; }

    public User? User { get; init; }

    public required DateTimeOffset LastUsedAt { get; init; }

    /// <summary>When it ends even if it is in use. Null if only not using it ends it.</summary>
    public DateTimeOffset? EndsAt { get; init; }
}
