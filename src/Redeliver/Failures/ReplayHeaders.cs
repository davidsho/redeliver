using System.Text;

using Microsoft.Extensions.Primitives;

using NATS.Client.Core;

namespace Redeliver.Failures;

/// <summary>
/// The headers to send with a replay. NATS acts on those that start with "Nats-", such as by dropping a message whose
/// ID it has seen, so they are renamed. All others stay as they were.
/// </summary>
public static class ReplayHeaders
{
    /// <summary>Has a character for every byte, so that values in any encoding are sent as they were.</summary>
    public static readonly Encoding Encoding = Encoding.Latin1;

    private const string ActedOn = "Nats-";
    private const string Original = "Original-";

    /// <summary>Returns null if there are none. Fails if NATS's client couldn't send one as it was.</summary>
    public static NatsHeaders? From(byte[]? stored)
    {
        var lines = stored is null ? [] : ReadLines(stored);
        ValidateCanBeSent(lines);

        var names = lines.Select(line => line.Name).ToHashSet();
        // NATS tells names apart by case, but the client doesn't unless asked.
        var headers = new NatsHeaders(caseSensitive: true);
        // One from an earlier replay holds the first value, which is the one to keep.
        foreach (var (name, value) in lines.Where(line => !IsActedOn(line.Name) || !names.Contains(Original + line.Name)))
        {
            var sent = IsActedOn(name) ? Original + name : name;
            headers[sent] = StringValues.Concat(headers.TryGetValue(sent, out var earlier) ? earlier : default, value);
        }

        return headers.Count > 0 ? headers : null;
    }

    private static bool IsActedOn(string name) => name.StartsWith(ActedOn, StringComparison.Ordinal);

    /// <summary>The first line holds the version. The value is null if a line has no colon.</summary>
    private static List<(string Name, string? Value)> ReadLines(byte[] stored) =>
        [.. Encoding.GetString(stored)
            .Split("\r\n")
            .Skip(1)
            .Where(line => line.Length > 0)
            .Select(line => line.Split(':', 2))
            .Select(parts => (parts[0], WithoutSeparator(parts.ElementAtOrDefault(1))))];

    /// <summary>The client writes one space after the colon, so only that one is left out here.</summary>
    private static string? WithoutSeparator(string? value) => value?.StartsWith(' ') == true ? value[1..] : value;

    private static void ValidateCanBeSent(List<(string Name, string? Value)> lines)
    {
        var wrong = lines.Find(line =>
            line.Value is null || line.Name.Length == 0 || !line.Name.All(character => character is > ' ' and <= '~'));
        if (wrong.Name is not null)
        {
            throw new ReplayProblemException(
                AuditResult.Failed,
                StatusCodes.Status422UnprocessableEntity,
                $"Nothing was sent, because Redeliver can't send the header \"{wrong.Name}\" unchanged.");
        }
    }
}
