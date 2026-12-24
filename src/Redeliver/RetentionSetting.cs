using System.Globalization;

namespace Redeliver;

/// <summary>Reads how long to keep something, in days, from an environment variable.</summary>
internal static class RetentionSetting
{
    private const int MostDays = 3650;

    public static TimeSpan Read(IConfiguration configuration, string setting, int defaultDays)
    {
        var text = configuration[setting];
        var days = defaultDays;
        if (!string.IsNullOrWhiteSpace(text)
            && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out days) || days is < 1 or > MostDays))
        {
            throw new InvalidSettingException(
                $"{setting} must be a whole number of days from 1 to {MostDays}, such as {defaultDays}.");
        }

        return TimeSpan.FromDays(days);
    }
}
