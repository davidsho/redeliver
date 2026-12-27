namespace Redeliver.Receivers;

/// <summary>Matches subjects as NATS does: * is exactly one part, and a final > is one part or more.</summary>
internal static class SubjectFilter
{
    public const string Everything = ">";
    public const string OnePart = "*";

    /// <summary>
    /// Whether NATS could use it as a subject or a filter: no part is empty, a wildcard is a part of its own, and > is
    /// only at the end.
    /// </summary>
    public static bool IsValid(string filter)
    {
        var parts = filter.Split('.');
        return !filter.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
            && parts.All(part => part.Length > 0 && (part is OnePart or Everything || !HasWildcard(part)))
            && !parts.SkipLast(1).Contains(Everything);
    }

    public static bool HasWildcard(string filter) => filter.Contains('*') || filter.Contains('>');

    public static bool MatchesAny(IEnumerable<string> filters, string subject) =>
        filters.Any(filter => Matches(filter, subject));

    public static bool Matches(string filter, string subject)
    {
        var wanted = filter.Split('.');
        var parts = subject.Split('.');
        var isOpenEnded = wanted[^1] == Everything;
        var named = isOpenEnded ? wanted[..^1] : wanted;
        return (isOpenEnded ? parts.Length >= wanted.Length : parts.Length == wanted.Length)
            && named.Zip(parts).All(pair => pair.First == OnePart || pair.First == pair.Second);
    }
}
