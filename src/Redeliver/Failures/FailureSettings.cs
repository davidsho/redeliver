namespace Redeliver.Failures;

/// <summary>How long failures are kept, from an environment variable.</summary>
public sealed record FailureSettings(TimeSpan Retention)
{
    public static FailureSettings Read(IConfiguration configuration) =>
        new(RetentionSetting.Read(configuration, "FAILURE_RETENTION_DAYS", defaultDays: 30));
}
