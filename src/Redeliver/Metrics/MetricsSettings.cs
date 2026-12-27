using System.Globalization;

namespace Redeliver.Metrics;

/// <summary>Where to offer the metrics, from an environment variable. The port is null if they are off.</summary>
public sealed record MetricsSettings(int? Port)
{
    public const string PortSetting = "METRICS_PORT";

    public static MetricsSettings Read(IConfiguration configuration)
    {
        var text = configuration[PortSetting];
        int? port = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            port = ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                ? number
                : throw new InvalidSettingException($"{PortSetting} must be a port from 1 to 65535, such as 9090.");
        }

        return new MetricsSettings(port);
    }
}
