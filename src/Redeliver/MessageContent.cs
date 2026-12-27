using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Redeliver;

/// <summary>A message's headers and body, in a form the page can show.</summary>
public sealed record MessageContent(IEnumerable<MessageHeader> Headers, MessageBody Body)
{
    public static MessageContent From(byte[]? headers, byte[]? body) =>
        new(headers is null ? [] : MessageHeader.ReadAll(headers), MessageBody.From(body ?? []));
}

public sealed record MessageHeader(string Name, string Value)
{
    /// <summary>
    /// Reads "Name: value" lines, after a first line with the version. Services can send anything here, so a line
    /// without a colon is kept as a name without a value.
    /// </summary>
    public static IEnumerable<MessageHeader> ReadAll(byte[] headers) =>
        Encoding.UTF8.GetString(headers)
            .Split("\r\n")
            .Skip(1)
            .Where(line => line.Length > 0)
            .Select(line => line.Split(':', 2))
            .Select(parts => new MessageHeader(parts[0], parts.ElementAtOrDefault(1)?.Trim() ?? ""));
}

/// <summary>A body as text to show. The size is of the whole body, even if the text was cut.</summary>
public sealed record MessageBody(long Size, BodyFormat Format, string Text, bool IsCut)
{
    private const int MostBytesShown = 1024 * 1024;
    private const int HexBytesPerLine = 16;

    /// <summary>Leaves characters such as é and &lt; readable. The page shows the result as text, never as HTML.</summary>
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static MessageBody From(byte[] body)
    {
        var isCut = body.Length > MostBytesShown;
        var shown = body.AsMemory(0, Math.Min(body.Length, MostBytesShown));
        // The start of a JSON body isn't valid JSON, so a cut one is shown as other text is.
        var json = isCut ? null : FormatJson(shown);
        var text = json ?? ReadText(shown.Span, isCut);
        var format = json is not null ? BodyFormat.Json : text is not null ? BodyFormat.Text : BodyFormat.Binary;
        return new MessageBody(body.Length, format, text ?? FormatHex(shown), isCut);
    }

    /// <summary>
    /// Returns the whole body as it is, or null if it can't be edited as text: if the page shows it as binary, or doesn't
    /// show all of it.
    /// </summary>
    public static string? ReadEditable(byte[] body)
    {
        var isShownWhole = body.Length <= MostBytesShown;
        var text = isShownWhole ? ReadUtf8(body, isCut: false) : null;
        return text is not null && (IsReadable(text) || FormatJson(body) is not null) ? text : null;
    }

    /// <summary>Returns null if it isn't JSON. Done here because a browser would round large numbers.</summary>
    private static string? FormatJson(ReadOnlyMemory<byte> body)
    {
        string? formatted = null;
        try
        {
            using var json = JsonDocument.Parse(body);
            formatted = JsonSerializer.Serialize(json, Indented);
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException)
        {
            // Not JSON, or JSON with an escaped half of a character, which can't be written again.
        }

        return formatted;
    }

    /// <summary>
    /// Returns null if it isn't meant to be read as text: not valid UTF-8, or with control characters other than tabs
    /// and line ends. A character that was cut in half at the end is left out.
    /// </summary>
    private static string? ReadText(ReadOnlySpan<byte> body, bool isCut)
    {
        var text = ReadUtf8(body, isCut);
        return text is not null && IsReadable(text) ? text : null;
    }

    private static string? ReadUtf8(ReadOnlySpan<byte> body, bool isCut)
    {
        var characters = new char[body.Length];
        var result = Utf8.ToUtf16(
            body, characters, out _, out var count, replaceInvalidSequences: false, isFinalBlock: !isCut);
        return result == OperationStatus.InvalidData ? null : new string(characters, 0, count);
    }

    private static bool IsReadable(string text) =>
        !text.Any(character => char.IsControl(character) && character is not ('\t' or '\r' or '\n'));

    private static string FormatHex(ReadOnlyMemory<byte> body) =>
        string.Join('\n', body.ToArray().Chunk(HexBytesPerLine)
            .Select(line => BitConverter.ToString(line).Replace('-', ' ').ToLowerInvariant()));
}

[JsonConverter(typeof(JsonStringEnumConverter<BodyFormat>))]
public enum BodyFormat
{
    [JsonStringEnumMemberName("json")]
    Json,

    [JsonStringEnumMemberName("text")]
    Text,

    [JsonStringEnumMemberName("binary")]
    Binary
}
