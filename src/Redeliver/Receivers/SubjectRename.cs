using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using NATS.Client.JetStream.Models;

namespace Redeliver.Receivers;

/// <summary>Renames a subject as NATS does when a stream stores or copies a message.</summary>
internal static partial class SubjectRename
{
    /// <summary>Returns null if the rename isn't for this subject.</summary>
    public static string? Apply(SubjectTransform rename, string subject)
    {
        var from = string.IsNullOrEmpty(rename.Src) ? SubjectFilter.Everything : rename.Src;
        string? renamed = null;
        if (SubjectFilter.Matches(from, subject))
        {
            renamed = string.IsNullOrEmpty(rename.Dest) ? subject : Build(from, rename.Dest, subject);
        }

        return renamed;
    }

    private static string Build(string from, string to, string subject)
    {
        var pattern = from.Split('.');
        var parts = subject.Split('.');
        // What $1 or {{wildcard(1)}} stands for comes first.
        var wildcards = parts.Where((_, index) => index < pattern.Length && pattern[index] == SubjectFilter.OnePart).ToArray();
        var rest = string.Join('.', parts.Skip(pattern.Length - 1));
        return string.Join(
            '.', to.Split('.').Select(part => part == SubjectFilter.Everything ? rest : BuildPart(part, wildcards, subject)));
    }

    private static string BuildPart(string part, string[] wildcards, string subject)
    {
        var numbered = NumberedWildcard().Match(part);
        var function = Function().Match(part);
        var arguments = function.Groups["arguments"].Value.Split(',');
        return function.Groups["name"].Value.ToUpperInvariant() switch
        {
            "" => numbered.Success ? Wildcard(numbered.Groups["number"].Value) : part,
            "WILDCARD" => Wildcard(arguments[0]),
            "PARTITION" => Partition(
                arguments[0], arguments.Length == 1 ? subject : string.Concat(arguments.Skip(1).Select(Wildcard))),
            // The rest are rare, and one of them is random. A guess could leave out a receiver.
            _ => throw NotUnderstood()
        };

        string Wildcard(string number) =>
            wildcards.ElementAtOrDefault(ReadNumber(number) - 1) ?? throw NotUnderstood();

        string Partition(string count, string text) =>
            PartitionOf(text, ReadNumber(count)).ToString(CultureInfo.InvariantCulture);

        int ReadNumber(string number) =>
            int.TryParse(number, CultureInfo.InvariantCulture, out var read) ? read : throw NotUnderstood();

        RefusedException NotUnderstood() => new(
            StatusCodes.Status501NotImplemented,
            $"Redeliver can't work out who would receive this message, because a stream renames it with {part}.");
    }

    /// <summary>NATS picks the partition from the text's 32-bit FNV-1a hash. With a count of 0, it is always 0.</summary>
    private static uint PartitionOf(string text, int count)
    {
        var hash = Encoding.UTF8.GetBytes(text).Aggregate(2166136261, (hash, next) => unchecked((hash ^ next) * 16777619));
        return count == 0 ? 0 : hash % unchecked((uint)count);
    }

    [GeneratedRegex(@"^\$(?<number>[0-9]+)$")]
    private static partial Regex NumberedWildcard();

    [GeneratedRegex(@"^\{\{\s*(?<name>[^\s(]+)\s*\((?<arguments>.*)\)\s*\}\}$")]
    private static partial Regex Function();
}
