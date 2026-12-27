using System.Text;

using Microsoft.Extensions.Primitives;

using NATS.Client.Core;

namespace Redeliver.Failures;

/// <summary>
/// The headers to send with a replay, an edited copy or a new message. NATS acts on those that start with "Nats-", such as by
/// dropping a message whose ID it has seen, so they are renamed. All others stay as they were.
/// </summary>
public static class SentHeaders
{
    /// <summary>Has a character for every byte, so that values in any encoding are sent as they were.</summary>
    public static readonly Encoding Encoding = Encoding.Latin1;

    private const string ActedOn = "Nats-";
    private const string Original = "Original-";

    /// <summary>Returns the headers of a stored message under the names they are sent with.</summary>
    public static IReadOnlyList<HeaderToSend> Read(byte[]? stored)
    {
        var lines = stored is null ? [] : ReadLines(stored);
        var names = lines.Select(line => line.Name).ToHashSet();
        return
        [
            // One from an earlier replay holds the first value, which is the one to keep.
            .. lines.Where(line => !IsActedOn(line.Name) || !names.Contains(Original + line.Name))
                .Select(line => IsActedOn(line.Name) ? line with { Name = Original + line.Name } : line)
        ];
    }

    /// <summary>Returns null if there are none. Fails if NATS's client couldn't send one as it was.</summary>
    public static NatsHeaders? Build(IReadOnlyList<HeaderToSend> lines)
    {
        ValidateCanBeSent(lines);

        // NATS tells names apart by case, but the client doesn't unless asked.
        var headers = new NatsHeaders(caseSensitive: true);
        foreach (var (name, value) in lines)
        {
            headers[name] = StringValues.Concat(headers.TryGetValue(name, out var earlier) ? earlier : default, value);
        }

        return headers.Count > 0 ? headers : null;
    }

    public static bool IsActedOn(string name) => name.StartsWith(ActedOn, StringComparison.Ordinal);

    /// <summary>Whether NATS's client accepts the name.</summary>
    public static bool IsPossibleName(string name) =>
        name.Length > 0 && name.All(character => character is > ' ' and <= '~' and not ':');

    /// <summary>The first line holds the version.</summary>
    private static List<HeaderToSend> ReadLines(byte[] stored) =>
        [.. Encoding.GetString(stored)
            .Split("\r\n")
            .Skip(1)
            .Where(line => line.Length > 0)
            .Select(line => line.Split(':', 2))
            .Select(parts => new HeaderToSend(parts[0], WithoutSeparator(parts.ElementAtOrDefault(1))))];

    /// <summary>The client writes one space after the colon, so only that one is left out here.</summary>
    private static string? WithoutSeparator(string? value) => value?.StartsWith(' ') == true ? value[1..] : value;

    private static void ValidateCanBeSent(IReadOnlyList<HeaderToSend> lines)
    {
        var wrong = lines.FirstOrDefault(line => line.Value is null || !IsPossibleName(line.Name));
        if (wrong is not null)
        {
            throw new SendProblemException(
                AuditResult.Failed,
                StatusCodes.Status422UnprocessableEntity,
                $"Nothing was sent, because Redeliver can't send the header \"{wrong.Name}\" unchanged.");
        }
    }
}

/// <summary>
/// Has a character for every byte, as <see cref="SentHeaders.Encoding"/> does. The value is null if the stored line had
/// no colon.
/// </summary>
public sealed record HeaderToSend(string Name, string? Value);
