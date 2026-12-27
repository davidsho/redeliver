using Redeliver.Failures;
using Redeliver.Receivers;

namespace Redeliver.Editing;

/// <summary>
/// Where edited copies and new messages may be sent, from an environment variable. The subjects can hold NATS
/// wildcards. There are none until an administrator sets them, and until then nothing can be sent. Replays don't depend
/// on this.
/// </summary>
public sealed record AllowedSubjects(IReadOnlyList<string> Filters)
{
    private const string Setting = "ALLOWED_SUBJECTS";

    /// <summary>NATS closes the connection of a client that sends one of over about 4,000.</summary>
    private const int MostCharacters = 1000;

    public static AllowedSubjects Read(IConfiguration configuration)
    {
        var filters = (configuration[Setting] ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct()
            .ToList();
        ValidateFilters(filters);
        return new AllowedSubjects(filters);
    }

    /// <summary>Refuses what can't be the subject of a message, whatever the list says.</summary>
    public static void ValidateSyntax(string subject)
    {
        var reason = subject switch
        {
            "" => "Enter a subject.",
            { Length: > MostCharacters } => $"Enter a subject of up to {MostCharacters} characters.",
            _ when SubjectFilter.HasWildcard(subject) => "A message can't be sent to a subject with the wildcards * or >.",
            _ when !SubjectFilter.IsValid(subject) =>
                "This isn't a valid subject. It can't contain spaces, start or end with a dot, or have two dots in a row.",
            _ => null
        };
        if (reason is not null)
        {
            throw new RefusedException(StatusCodes.Status400BadRequest, $"{reason} Nothing was sent.");
        }
    }

    public void ValidateAllowed(string subject)
    {
        MessageSender.ValidateNotReserved(subject);
        if (!SubjectFilter.MatchesAny(Filters, subject))
        {
            var reason = Filters.Count == 0
                ? $"An administrator must first set {Setting} to the subjects that messages may be sent to."
                : $"{Setting} doesn't allow messages to {subject}.";
            throw new SendProblemException(
                AuditResult.Refused, StatusCodes.Status403Forbidden, $"{reason} Nothing was sent.");
        }
    }

    private static void ValidateFilters(List<string> filters)
    {
        var wrong = filters.Find(filter => !SubjectFilter.IsValid(filter));
        if (wrong is not null)
        {
            throw new InvalidSettingException(
                $"{Setting} contains \"{wrong}\", which isn't a valid subject. Separate subjects with commas. They can use "
                + "NATS wildcards, such as orders.*,payments.>.");
        }
    }
}
