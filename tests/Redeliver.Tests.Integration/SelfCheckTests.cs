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
    /// <summary>Nothing listens here. It stands in for the port that the image sets, unless a test changes it.</summary>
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
    [InlineData(UnusedPort, "refused")]
    [InlineData("", "ASPNETCORE_HTTP_PORTS")]
    public async Task It_fails_and_says_why_when_nothing_answers(string port, string reason)
    {
        var (exitCode, error) = await RunAsync(("ASPNETCORE_HTTP_PORTS", port));

        exitCode.ShouldBe(1);
        error.ShouldStartWith("Redeliver is not healthy: ");
        error.ShouldContain(reason);
    }

    /// <summary>The second address shows too that an app which listens only there is asked there.</summary>
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.2")]
    public async Task It_fails_before_Docker_gives_up_on_it_when_the_app_accepts_connections_but_never_answers(
        string address)
    {
        using var frozen = new TcpListener(IPAddress.Parse(address), port: 0);
        frozen.Start();

        var asked = Stopwatch.StartNew();
        var (exitCode, _) = await RunAsync(("ASPNETCORE_URLS", $"http://{frozen.LocalEndpoint}"));

        exitCode.ShouldBe(1);
        frozen.Pending().ShouldBeTrue("the check should have connected");
        asked.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10), "the Dockerfile gives it this long");
    }

    private static Task<(int ExitCode, string Error)> RunAsync(params (string Setting, string Value)[] settings) =>
        AppProcess.RunAsync(["check-health"], [("ASPNETCORE_HTTP_PORTS", UnusedPort), .. settings]);
}
