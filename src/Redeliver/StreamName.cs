namespace Redeliver;

public static class StreamName
{
    /// <summary>NATS reads a name as part of a subject, where these mean something else.</summary>
    public static bool IsPossible(string name) =>
        name.Length > 0
        && !name.Any(character => char.IsWhiteSpace(character) || character is '.' or '*' or '>');
}
