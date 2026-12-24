namespace Redeliver;

/// <summary>
/// Who did what, when, and the result. It is saved before the action, with the result unknown, so that an action can't
/// happen without being recorded. The result is saved together with what the action changes. An action that changes only
/// the database can save all of it at once instead.
/// </summary>
public sealed class AuditEntry
{
    public long Id { get; init; }

    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;

    public required AuditAction Action { get; init; }

    /// <summary>As it was entered. When signing in or setting up fails, there may be no such user.</summary>
    public required string Username { get; init; }

    public required string NormalisedUsername { get; init; }

    /// <summary>
    /// Whose account it changed, if a user's. Usernames don't change and users aren't deleted, so it stays right.
    /// </summary>
    public string? AffectedUsername { get; init; }

    /// <summary>What it was about, if a failure. The failure is deleted before this entry is.</summary>
    public long? FailureId { get; init; }

    /// <summary>Where a message was sent, if one was.</summary>
    public string? Subject { get; init; }

    public AuditResult Result { get; set; } = AuditResult.Unknown;

    /// <summary>
    /// More about the result, such as where a message was stored or why it wasn't. For a discard, the reason the user
    /// gave, if any. For a role, what it was and is. Never a password.
    /// </summary>
    public string? Detail { get; set; }
}

public enum AuditAction
{
    SetUp,
    SignIn,
    SignOut,
    Replay,
    Discard,
    Reopen,
    AddUser,
    ChangeRole,
    ResetPassword,
    DisableUser,
    EnableUser,
    ChangePassword
}

public enum AuditResult
{
    /// <summary>Redeliver stopped, or lost its database, before it could save the result.</summary>
    Unknown,

    Succeeded,

    /// <summary>The password or setup code was wrong, or a message was certainly not stored.</summary>
    Failed,

    /// <summary>
    /// It wasn't tried: there were too many failed attempts, an Admin already exists, the user is disabled, their
    /// session ended meanwhile, or messages mustn't be sent to that subject.
    /// </summary>
    Refused,

    /// <summary>A message was sent, but JetStream didn't say whether it was stored.</summary>
    Unconfirmed
}
