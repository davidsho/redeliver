using System.Text;

using NATS.Client.Core;

using Redeliver.Failures;

namespace Redeliver.Editing;

/// <summary>The message that an edited copy starts from. The headers and body are as NATS stored them.</summary>
public sealed record MessageToEdit(string Subject, byte[]? Headers, byte[] Body)
{
    /// <summary>What the form starts with. Its headers have the names that they are sent with.</summary>
    public Draft ToDraft(AllowedSubjects allowed) =>
        new(
            Subject,
            ReplayHeaders.Read(Headers).Select(header => new DraftHeader(ToText(header.Name), ToText(header.Value ?? ""))),
            new DraftBody(Body.Length, MessageBody.ReadEditable(Body)),
            allowed.Filters);

    /// <summary>Returns the message to send. What the user left alone keeps its bytes.</summary>
    public EditedCopy Apply(MessageEdit edit)
    {
        AllowedSubjects.ValidateSubject(edit.Subject);
        var originals = ReplayHeaders.Read(Headers);
        return new EditedCopy(
            edit.Subject,
            [.. edit.Headers.Select(header => Apply(header, originals))],
            edit.Body is null ? Body : ReadBody(edit.Body));
    }

    private static HeaderToSend Apply(HeaderEdit edit, IReadOnlyList<HeaderToSend> originals)
    {
        var isNew = edit.Original is null;
        ValidateHeader(edit, isNew, originals.Count);
        var original = isNew ? new HeaderToSend("", null) : originals[edit.Original!.Value];
        var isUnchanged = edit.Name is null && edit.Value is null;
        return isUnchanged
            ? original
            : new HeaderToSend(edit.Name ?? original.Name, edit.Value is null ? original.Value ?? "" : ToBytes(edit.Value));
    }

    private static void ValidateHeader(HeaderEdit edit, bool isNew, int originals)
    {
        if (isNew ? edit.Name is null || edit.Value is null : edit.Original < 0 || edit.Original >= originals)
        {
            throw Refused("Redeliver didn't understand the headers.");
        }

        if (edit.Name is not null && !ReplayHeaders.IsPossibleName(edit.Name))
        {
            throw Refused(
                $"\"{edit.Name}\" can't be the name of a header. Use letters, digits and punctuation, without spaces or colons.");
        }

        if (edit.Name is not null && ReplayHeaders.IsActedOn(edit.Name))
        {
            throw Refused(
                $"The header {edit.Name} can't be sent, because NATS acts on headers that start with Nats-. For example, it "
                + "can drop the message or remove others.");
        }

        if (edit.Value?.AsSpan().ContainsAny('\r', '\n') == true)
        {
            throw Refused("A header's value can't contain a line end.");
        }
    }

    private byte[] ReadBody(string text) =>
        MessageBody.ReadEditable(Body) is null
            ? throw Refused("This body can't be edited, because it isn't text or is over 1 MB.")
            : Encoding.UTF8.GetBytes(text);

    private static RefusedException Refused(string reason) =>
        new(StatusCodes.Status400BadRequest, $"{reason} Nothing was sent.");

    /// <summary>Services write headers in UTF-8. What isn't is shown with replacement characters.</summary>
    private static string ToText(string header) => Encoding.UTF8.GetString(ReplayHeaders.Encoding.GetBytes(header));

    private static string ToBytes(string text) => ReplayHeaders.Encoding.GetString(Encoding.UTF8.GetBytes(text));
}

/// <summary>A message with the user's changes, ready to send.</summary>
public sealed record EditedCopy(string Subject, IReadOnlyList<HeaderToSend> Headers, byte[] Body)
{
    public NatsHeaders? BuildHeaders() => ReplayHeaders.Build(Headers);
}

/// <summary>What the form starts with, and the subjects that the copy may be sent to.</summary>
public sealed record Draft(
    string Subject, IEnumerable<DraftHeader> Headers, DraftBody Body, IReadOnlyList<string> AllowedSubjects);

public sealed record DraftHeader(string Name, string Value);

/// <summary>The text is null if the body can't be edited.</summary>
public sealed record DraftBody(long Size, string? Text);

/// <summary>The message as the user left it. The body is null if they didn't change it.</summary>
public sealed record MessageEdit(string Subject, IReadOnlyList<HeaderEdit> Headers, string? Body = null);

/// <summary>
/// One header to send. Original is its place in the draft, unless it is new. The name and value are null if the user
/// didn't change them, because what the form showed may not hold every byte.
/// </summary>
public sealed record HeaderEdit(int? Original = null, string? Name = null, string? Value = null);
