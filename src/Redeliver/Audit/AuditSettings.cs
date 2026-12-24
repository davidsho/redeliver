namespace Redeliver.Audit;

/// <summary>How long audit entries are kept, from an environment variable.</summary>
public sealed record AuditSettings(TimeSpan Retention)
{
    public static AuditSettings Read(IConfiguration configuration) =>
        new(RetentionSetting.Read(configuration, "AUDIT_RETENTION_DAYS", defaultDays: 365));
}
