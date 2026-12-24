using System.Globalization;

namespace Redeliver.Failures;

/// <summary>How long failures are kept, from an environment variable.</summary>
public sealed record FailureSettings(TimeSpan Retention)
{
    private const string RetentionSetting = "FAILURE_RETENTION_DAYS";
    private const int DefaultDays = 30;
    private const int MostDays = 3650;

    public static FailureSettings Read(IConfiguration configuration)
    {
        var text = configuration[RetentionSetting];
        var days = DefaultDays;
        if (!string.IsNullOrWhiteSpace(text)
            && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out days) || days is < 1 or > MostDays))
        {
            throw new InvalidSettingException(
                $"{RetentionSetting} must be a whole number of days from 1 to {MostDays}, such as {DefaultDays}.");
        }

        return new FailureSettings(TimeSpan.FromDays(days));
    }
}
