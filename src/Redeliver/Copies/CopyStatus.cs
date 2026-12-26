namespace Redeliver.Copies;

/// <summary>
/// What the page shows about the copy of a stream. Problem says what is wrong, if anything is. Progress is null while
/// nothing is being copied.
/// </summary>
public sealed record CopyStatus(string Stream, string? Problem = null, CopyProgress? Progress = null);

/// <summary>
/// Behind is how many of the stream's messages aren't in the copy yet. Held is how many the stream can't remove yet
/// because the copy hasn't confirmed them, even if its consumers have handled them. Bytes is the space the copy uses.
/// </summary>
public sealed record CopyProgress(long Behind, long Held, long Bytes);
