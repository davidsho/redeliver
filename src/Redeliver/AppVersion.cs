using System.Reflection;

namespace Redeliver;

/// <summary>The version this was built as. A build that isn't a release has the one in Directory.Build.props.</summary>
public static partial class AppVersion
{
    private static readonly string Current = typeof(AppVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    public static void LogVersion(this ILogger logger) => LogStarting(logger, Current);

    [LoggerMessage(LogLevel.Information, "Redeliver {Version} is starting")]
    private static partial void LogStarting(ILogger logger, string version);
}
