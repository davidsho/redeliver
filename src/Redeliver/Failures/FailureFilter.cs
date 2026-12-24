using System.Text.RegularExpressions;

namespace Redeliver.Failures;

/// <summary>
/// Which failures to list. Anything left out or empty matches every failure. The subject can hold NATS wildcards, and a
/// failure whose message is no longer available has none, so it matches no subject filter. Until isn't included, so
/// that one range can end where the next begins.
/// </summary>
/// <remarks>Status is text because ASP.NET Core would accept only "Open", and the list says "open".</remarks>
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
        ValidateText();
        var status = ReadStatus();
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

        if (status is not null)
        {
            failures = failures.Where(failure => failure.Status == status);
        }

        return failures;
    }

    private void ValidateText()
    {
        // PostgreSQL refuses it in text, which would look like a problem with the database.
        if (new[] { Stream, Consumer, Subject }.Any(text => text?.Contains('\0') == true))
        {
            throw new RefusedException(StatusCodes.Status400BadRequest, "A filter can't contain a null character.");
        }
    }

    /// <summary>
    /// Returns null for any status. Accepts only the names, because Enum.Parse also takes numbers and lists.
    /// </summary>
    private FailureStatus? ReadStatus()
    {
        var statuses = Enum.GetValues<FailureStatus>()
            .Where(status => status.ToString().Equals(Status, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var isAny = string.IsNullOrEmpty(Status) || Status.Equals("any", StringComparison.OrdinalIgnoreCase);
        if (!isAny && statuses.Count == 0)
        {
            throw new RefusedException(
                StatusCodes.Status400BadRequest, "The status can be open, replayed, discarded or any.");
        }

        return statuses.Count == 0 ? null : statuses[0];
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
