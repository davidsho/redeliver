namespace Redeliver.Copies;

/// <summary>Which streams are copied, and the limits of each copy, from environment variables.</summary>
public sealed record CopySettings(IReadOnlyList<string> Streams, TimeSpan Retention, long MaxBytes)
{
    private const int HoursInTenYears = 87600;
    private const int MegabytesInTerabyte = 1024 * 1024;
    private const long BytesInMegabyte = 1024 * 1024;

    public static CopySettings Read(IConfiguration configuration)
    {
        var streams = (configuration["COPY_STREAMS"] ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct();
        var hours = WholeNumberSetting.Read(configuration, "COPY_RETENTION_HOURS", "hours", 24, HoursInTenYears);
        var megabytes = WholeNumberSetting.Read(configuration, "COPY_MAX_MB", "megabytes", 1024, MegabytesInTerabyte);
        return new CopySettings([.. streams], TimeSpan.FromHours(hours), megabytes * BytesInMegabyte);
    }
}
