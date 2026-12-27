using System.Text;

using NATS.Client.Core;

using Redeliver.Failures;

namespace Redeliver.Editing;

/// <summary>
/// The message that an edited copy starts from, or an empty one for a new message. The headers and body are as NATS
/// stored them.
/// </summary>
public sealed record MessageToEdit(string Subject, byte[]? Headers, byte[] Body)
{
    /// <summary>What a new message starts from.</summary>
    public static readonly MessageToEdit Empty = new("", null, []);

    /// <summary>What the form starts with. Its headers have the names that they are sent with.</summary>
    public Draft ToDraft(AllowedSubjects allowed) =>
        new(
            Subject,
            SentHeaders.Read(Headers).Select(header => new DraftHeader(DecodeUtf8(header.Name), DecodeUtf8(header.Value ?? ""))),
            new DraftBody(Body.Length, MessageBody.ReadEditable(Body)),
            allowed.Filters);

    /// <summary>Returns the message to send. What the user left alone keeps its bytes.</summary>
    public EditedMessage Apply(MessageEdit edit)
    {
        AllowedSubjects.ValidateSyntax(edit.Subject);
        if (edit.Headers.Any(header => header is null))
        {
            throw NotUnderstood();
        }

        var originals = SentHeaders.Read(Headers);
        return new EditedMessage(
            edit.Subject,
            [.. edit.Headers.Select(header => Apply(header, originals))],
            edit.Body is null ? Body : ReadBody(edit.Body),
            edit.WithoutStream);
    }

    private static HeaderToSend Apply(HeaderEdit edit, IReadOnlyList<HeaderToSend> originals)
    {
        var isNew = edit.Original is null;
        ValidateHeader(edit, isNew, originals);
        var original = isNew ? new HeaderToSend("", null) : originals[edit.Original!.Value];
        var isUnchanged = edit.Name is null && edit.Value is null;
        return isUnchanged
            ? original
            : new HeaderToSend(edit.Name ?? original.Name, edit.Value is null ? original.Value ?? "" : EncodeUtf8(edit.Value));
    }

    private static void ValidateHeader(HeaderEdit edit, bool isNew, IReadOnlyList<HeaderToSend> originals)
    {
        if (isNew ? edit.Name is null || edit.Value is null : edit.Original < 0 || edit.Original >= originals.Count)
        {
            throw NotUnderstood();
        }

        if (edit.Name is not null && !SentHeaders.IsPossibleName(edit.Name))
        {
            throw Refused(
                $"\"{edit.Name}\" can't be the name of a header. Use letters, digits and punctuation, without spaces or colons.");
        }

        if (edit.Name is not null && SentHeaders.IsActedOn(edit.Name))
        {
            throw Refused(
                $"The header {edit.Name} can't be sent, because NATS acts on headers that start with Nats-. For example, it "
                + "can drop the message or remove others.");
        }

        if (edit.Value?.AsSpan().ContainsAny('\r', '\n') == true)
        {
            var name = edit.Name ?? DecodeUtf8(originals[edit.Original!.Value].Name);
            throw Refused($"The value of the header \"{name}\" can't contain a line end.");
        }
    }

    private byte[] ReadBody(string text) =>
        MessageBody.ReadEditable(Body) is null
            ? throw Refused("This body can't be edited, because it isn't text or is over 1 MB.")
            : Encoding.UTF8.GetBytes(text);

    private static RefusedException NotUnderstood() => Refused("Redeliver didn't understand the headers.");

    private static RefusedException Refused(string reason) =>
        new(StatusCodes.Status400BadRequest, $"{reason} Nothing was sent.");

    /// <summary>
    /// Returns what the form shows for a stored header, which has a character for every byte. Services write headers in
    /// UTF-8. What isn't is shown with replacement characters.
    /// </summary>
    private static string DecodeUtf8(string stored) => Encoding.UTF8.GetString(SentHeaders.Encoding.GetBytes(stored));

    /// <summary>Returns the UTF-8 bytes of what the user typed, as a string with a character for every byte.</summary>
    private static string EncodeUtf8(string typed) => SentHeaders.Encoding.GetString(Encoding.UTF8.GetBytes(typed));
}

/// <summary>A message with the user's changes, ready to send. WithoutStream is as in <see cref="MessageEdit"/>.</summary>
public sealed record EditedMessage(
    string Subject, IReadOnlyList<HeaderToSend> Headers, byte[] Body, bool WithoutStream)
{
    public NatsHeaders? BuildHeaders() => SentHeaders.Build(Headers);
}

/// <summary>What the form starts with, and the subjects that the message may be sent to.</summary>
public sealed record Draft(
    string Subject, IEnumerable<DraftHeader> Headers, DraftBody Body, IReadOnlyList<string> AllowedSubjects);

public sealed record DraftHeader(string Name, string Value);

/// <summary>The text is null if the body can't be edited.</summary>
public sealed record DraftBody(long Size, string? Text);

/// <summary>
/// The message as the user left it. The body is null if they didn't change it. WithoutStream is true if they saw that no
/// stream stores the subject, and chose to send the message although nothing can confirm it.
/// </summary>
public sealed record MessageEdit(
    string Subject, IReadOnlyList<HeaderEdit> Headers, string? Body = null, bool WithoutStream = false);

/// <summary>
/// One header to send. Original is its place in the draft, unless it is new. The name and value are null if the user
/// didn't change them, because what the form showed may not hold every byte.
/// </summary>
public sealed record HeaderEdit(int? Original = null, string? Name = null, string? Value = null);
