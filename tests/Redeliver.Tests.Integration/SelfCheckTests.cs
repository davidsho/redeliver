using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Runs the command that Docker runs in the container, as a process of its own, because Docker looks at the exit code.
/// check-image.sh checks what Docker makes of it.
/// </summary>
public sealed class SelfCheckTests(ListeningAppWithAdmin fixture) : IClassFixture<ListeningAppWithAdmin>
{
    /// <summary>What the image sets, unless a test changes it. Nothing listens there.</summary>
    private const string UnusedPort = "1";

    [Theory]
    [InlineData("ASPNETCORE_HTTP_PORTS", "{0}")]
    [InlineData("ASPNETCORE_HTTP_PORTS", "{0};1")]
    [InlineData("ASPNETCORE_URLS", "http://+:{0}")]
    [InlineData("ASPNETCORE_URLS", "https://0.0.0.0:1;http://0.0.0.0:{0}/")]
    [InlineData("ASPNETCORE_URLS", "http://[::]:{0}")]
    [InlineData("ASPNETCORE_URLS", "http://127.0.0.1:{0}")]
    public async Task It_passes_when_the_app_answers_on_the_address_it_was_told_to_use(string setting, string value)
    {
        var (exitCode, error) = await RunAsync((setting, string.Format(null, value, fixture.Address.Port)));

        error.ShouldBeEmpty();
        exitCode.ShouldBe(0);
    }

    [Fact]
    public async Task It_asks_the_app_directly_even_if_the_container_uses_a_proxy()
    {
        var (exitCode, _) = await RunAsync(
            ("ASPNETCORE_HTTP_PORTS", $"{fixture.Address.Port}"), ("http_proxy", $"http://127.0.0.1:{UnusedPort}"));

        exitCode.ShouldBe(0);
    }

    [Theory]
    [InlineData("ASPNETCORE_HTTP_PORTS", UnusedPort)]
    [InlineData("ASPNETCORE_HTTP_PORTS", "")]
    public async Task It_fails_and_says_why_when_nothing_answers(string setting, string value)
    {
        var (exitCode, error) = await RunAsync((setting, value));

        exitCode.ShouldBe(1);
        error.ShouldStartWith("Redeliver is not healthy: ");
    }

    [Fact]
    public async Task It_fails_before_Docker_gives_up_on_it_when_the_app_accepts_connections_but_never_answers()
    {
        using var frozen = new TcpListener(IPAddress.Loopback, port: 0);
        frozen.Start();

        var asked = Stopwatch.StartNew();
        var (exitCode, _) = await RunAsync(("ASPNETCORE_HTTP_PORTS", $"{((IPEndPoint)frozen.LocalEndpoint).Port}"));

        exitCode.ShouldBe(1);
        asked.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10), "the Dockerfile gives it this long");
    }

    private static async Task<(int ExitCode, string Error)> RunAsync(params (string Setting, string Value)[] settings)
    {
        var start = new ProcessStartInfo(
            "dotnet", [Path.Combine(AppContext.BaseDirectory, "Redeliver.dll"), "check-health"])
        {
            RedirectStandardError = true,
            Environment = { ["ASPNETCORE_HTTP_PORTS"] = UnusedPort }
        };
        foreach (var (setting, value) in settings)
        {
            start.Environment[setting] = value;
        }

        using var check = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var error = await check.StandardError.ReadToEndAsync(timeout.Token);
            await check.WaitForExitAsync(timeout.Token);
            return (check.ExitCode, error);
        }
        finally
        {
            check.Kill();
        }
    }
}
