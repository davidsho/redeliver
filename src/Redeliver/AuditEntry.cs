using System.Text.Json.Serialization;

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

    /// <summary>Empty if the identity provider named someone who has no user, because their name can be another user's.</summary>
    public required string NormalisedUsername { get; init; }

    /// <summary>
    /// Whose account it changed, if a user's. Usernames don't change and users aren't deleted, so it stays right.
    /// </summary>
    public string? AffectedUsername { get; init; }

    /// <summary>What it was about, if a failure. The failure is deleted before this entry is.</summary>
    public long? FailureId { get; init; }

    /// <summary>
    /// The bulk replay that was started, cancelled or resumed, or that a replay belongs to. It is deleted before this entry is.
    /// </summary>
    public long? BulkReplayId { get; init; }

    /// <summary>The stream that the original of an edited copy was read from, unless it was a failure's.</summary>
    public string? OriginalStream { get; init; }

    public long? OriginalSequence { get; init; }

    /// <summary>Where a message was sent, if one was.</summary>
    public string? Subject { get; init; }

    public AuditResult Result { get; set; } = AuditResult.Unknown;

    /// <summary>
    /// More about the result, such as where a message was stored or why it wasn't. For a discard, the reason the user
    /// gave, if any. For a role, or a sign-in that changed it, what it was and is. For a bulk replay, which failures it was for. Never a password.
    /// </summary>
    public string? Detail { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<AuditAction>))]
public enum AuditAction
{
    [JsonStringEnumMemberName("setUp")]
    SetUp,

    [JsonStringEnumMemberName("signIn")]
    SignIn,

    [JsonStringEnumMemberName("signOut")]
    SignOut,

    [JsonStringEnumMemberName("replay")]
    Replay,

    [JsonStringEnumMemberName("sendEditedCopy")]
    SendEditedCopy,

    [JsonStringEnumMemberName("sendNewMessage")]
    SendNewMessage,

    [JsonStringEnumMemberName("discard")]
    Discard,

    [JsonStringEnumMemberName("reopen")]
    Reopen,

    [JsonStringEnumMemberName("addUser")]
    AddUser,

    [JsonStringEnumMemberName("changeRole")]
    ChangeRole,

    [JsonStringEnumMemberName("resetPassword")]
    ResetPassword,

    [JsonStringEnumMemberName("disableUser")]
    DisableUser,

    [JsonStringEnumMemberName("enableUser")]
    EnableUser,

    [JsonStringEnumMemberName("changePassword")]
    ChangePassword,

    [JsonStringEnumMemberName("startBulkReplay")]
    StartBulkReplay,

    [JsonStringEnumMemberName("cancelBulkReplay")]
    CancelBulkReplay,

    [JsonStringEnumMemberName("resumeBulkReplay")]
    ResumeBulkReplay
}

[JsonConverter(typeof(JsonStringEnumConverter<AuditResult>))]
public enum AuditResult
{
    /// <summary>Redeliver stopped, or lost its database, before it could save the result.</summary>
    [JsonStringEnumMemberName("unknown")]
    Unknown,

    [JsonStringEnumMemberName("succeeded")]
    Succeeded,

    /// <summary>The password or setup code was wrong, or a message was certainly not stored.</summary>
    [JsonStringEnumMemberName("failed")]
    Failed,

    /// <summary>
    /// It wasn't tried: there were too many failed attempts, an Admin already exists, the user is disabled or
    /// must use single sign-on, their session ended meanwhile, the identity provider gives someone no role, or messages
    /// mustn't be sent to that subject.
    /// </summary>
    [JsonStringEnumMemberName("refused")]
    Refused,

    /// <summary>A message may have been sent, but NATS didn't confirm it.</summary>
    [JsonStringEnumMemberName("unconfirmed")]
    Unconfirmed,

    /// <summary>No stream stores the message's subject, but somebody was listening to it.</summary>
    [JsonStringEnumMemberName("sent")]
    Sent,

    /// <summary>No stream stores the message's subject, and nobody was listening to it.</summary>
    [JsonStringEnumMemberName("nobodyListening")]
    NobodyListening
}
