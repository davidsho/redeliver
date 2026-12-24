using System.Reflection;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class VersionTests
{
    [Fact]
    public async Task The_app_logs_its_version_when_it_starts()
    {
        // Only proves that it is logged. check-image.sh checks that a release has the right version.
        var version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        await using var app = await RedeliverApp.StartNewAsync();

        app.Log.ShouldContain(entry => entry.Message == $"Redeliver {version} is starting");
    }
}
