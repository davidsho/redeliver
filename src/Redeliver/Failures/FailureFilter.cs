using System.Text.RegularExpressions;

namespace Redeliver.Failures;

/// <summary>
/// Which failures to list. Anything left out or empty matches every failure. A failure whose message is no longer
/// available has no subject, so it matches no subject filter.
/// </summary>
/// <param name="Stream"></param>
/// <param name="Consumer"></param>
/// <param name="Subject">Can hold NATS wildcards.</param>
/// <param name="From"></param>
/// <param name="Status">Text, because ASP.NET Core would accept only "Open" and the list says "open".</param>
/// <param name="Until">Not included, so that one range can end where the next begins.</param>
public sealed record FailureFilter(
    string? Stream,
    string? Consumer,
    string? Subject,
    DateTimeOffset? From,
    DateTimeOffset? Until,
    string? Status)
{
    public IQueryable<Failure> Apply(IQueryable<Failure> failures)
    {
        Validate();
        if (!string.IsNullOrEmpty(Stream))
        {
            failures = failures.Where(failure => failure.Stream == Stream);
        }

        if (!string.IsNullOrEmpty(Consumer))
        {
            failures = failures.Where(failure => failure.Consumer == Consumer);
        }

        if (!string.IsNullOrEmpty(Subject))
        {
            var pattern = PatternFor(Subject);
            failures = failures.Where(failure => failure.Subject != null && Regex.IsMatch(failure.Subject, pattern));
        }

        if (From is not null)
        {
            var from = From.Value.ToUniversalTime();
            failures = failures.Where(failure => failure.AnnouncedAt >= from);
        }

        if (Until is not null)
        {
            var until = Until.Value.ToUniversalTime();
            failures = failures.Where(failure => failure.AnnouncedAt < until);
        }

        if (!string.IsNullOrEmpty(Status))
        {
            var status = Enum.Parse<FailureStatus>(Status, ignoreCase: true);
            failures = failures.Where(failure => failure.Status == status);
        }

        return failures;
    }

    private void Validate()
    {
        // PostgreSQL refuses it in text, which would look like a problem with the database.
        if (new[] { Stream, Consumer, Subject }.Any(text => text?.Contains('\0') == true))
        {
            throw new RefusedException(StatusCodes.Status400BadRequest, "A filter can't contain a null character.");
        }

        if (!string.IsNullOrEmpty(Status) && !Enum.TryParse<FailureStatus>(Status, ignoreCase: true, out _))
        {
            throw new RefusedException(
                StatusCodes.Status400BadRequest, "The status can be open, replayed or discarded.");
        }
    }

    /// <summary>
    /// Turns a NATS subject into a regular expression for PostgreSQL. As in NATS, "*" stands for one part of the
    /// subject, and "&gt;" for one or more at the end.
    /// </summary>
    private static string PatternFor(string subject)
    {
        var parts = subject.Split('.');
        var patterns = parts.Select((part, index) => part switch
        {
            "*" => "[^.]+",
            ">" when index == parts.Length - 1 => ".+",
            _ => Regex.Escape(part)
        });
        return $"^{string.Join("\\.", patterns)}$";
    }
}
