using NATS.Client.JetStream.Models;

namespace Redeliver.Receivers;

/// <summary>
/// Works out which streams would store a message, directly or by copying it from another stream. NATS has no request
/// for this: asked which streams match a subject, it leaves out those that copy.
/// </summary>
public static class StoredCopies
{
    /// <summary>
    /// Returns each stream with the subject it would store the message under, followed by the streams that copy from it.
    /// </summary>
    public static IReadOnlyList<StoredCopy> Find(IEnumerable<StreamConfig> streams, string subject)
    {
        // NATS stores nothing more in a sealed stream.
        var open = streams.Where(stream => !stream.Sealed).ToList();
        var found = new List<StoredCopy>();
        foreach (var stream in open.Where(stream => SubjectFilter.MatchesAny(stream.Subjects ?? [], subject)))
        {
            Store(stream, subject, []);
        }

        return found;

        void Store(StreamConfig stream, string arriving, IReadOnlyList<string> cameThrough)
        {
            // The stream's own rename comes after that of the copy.
            var own = stream.SubjectTransform;
            var copy = new StoredCopy(
                stream.Name!, (own is null ? null : SubjectRename.Apply(own, arriving)) ?? arriving);
            if (!found.Contains(copy))
            {
                found.Add(copy);
                CopyFrom(copy, [.. cameThrough, copy.Stream]);
            }
        }

        void CopyFrom(StoredCopy original, IReadOnlyList<string> cameThrough)
        {
            // Never back to a stream it came through, or a loop that renames the subject each time wouldn't end.
            foreach (var stream in open.Where(stream => !cameThrough.Contains(stream.Name!)))
            {
                foreach (var copied in SourcesOf(stream).Select(source => Copy(source, original)).OfType<string>())
                {
                    Store(stream, copied, cameThrough);
                }
            }
        }
    }

    private static IEnumerable<StreamSource> SourcesOf(StreamConfig stream) =>
        stream.Mirror is null ? stream.Sources ?? [] : [stream.Mirror];

    /// <summary>Returns the subject the message is copied under, or null if this source doesn't copy it.</summary>
    private static string? Copy(StreamSource source, StoredCopy original)
    {
        // An external source is a stream in another account or domain that may have the same name.
        var copies = source.External is null && source.Name == original.Stream;
        ICollection<SubjectTransform> renames = source.SubjectTransforms is { Count: > 0 } several
            ? several
            : [new SubjectTransform { Src = source.FilterSubject ?? "", Dest = "" }];
        return copies
            ? renames.Select(rename => SubjectRename.Apply(rename, original.Subject)).FirstOrDefault(copied => copied is not null)
            : null;
    }
}

/// <summary>A stream, and the subject it stores the message under.</summary>
public sealed record StoredCopy(string Stream, string Subject);
