namespace Redeliver;

/// <summary>Reads how long to keep something, in days, from an environment variable.</summary>
internal static class RetentionSetting
{
    public static TimeSpan Read(IConfiguration configuration, string setting, int defaultDays) =>
        TimeSpan.FromDays(WholeNumberSetting.Read(configuration, setting, "days", defaultDays, most: 3650));
}
