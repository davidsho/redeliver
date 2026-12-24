namespace Redeliver;

/// <summary>
/// Who did what, when, and the result. It is saved before the action, with the result unknown, so that an action can't
/// happen without being recorded. The result is saved together with what the action changes.
/// </summary>
public sealed class AuditEntry
{
    public long Id { get; init; }

    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;

    public required AuditAction Action { get; init; }

    /// <summary>As it was entered. When signing in or setting up fails, there may be no such user.</summary>
    public required string Username { get; init; }

    public required string NormalisedUsername { get; init; }

    public AuditResult Result { get; set; } = AuditResult.Unknown;
}

public enum AuditAction
{
    SetUp,
    SignIn,
    SignOut
}

public enum AuditResult
{
    /// <summary>Redeliver stopped, or lost its database, before it could save the result.</summary>
    Unknown,

    Succeeded,

    /// <summary>The password or setup code was wrong.</summary>
    Failed,

    /// <summary>It wasn't tried: there were too many failed attempts, or an Admin already exists.</summary>
    Refused
}
