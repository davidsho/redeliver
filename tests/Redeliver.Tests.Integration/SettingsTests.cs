using System.Diagnostics;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Runs the built app as its own process, because the exit code and message are what matter.</summary>
public sealed class SettingsTests
{
    [Fact]
    public async Task Without_a_NATS_address_the_app_exits_with_an_error_naming_the_setting()
    {
        var (exitCode, error) = await RunAppAsync(natsUrl: "", credentialsFile: "");

        exitCode.ShouldBe(1);
        error.ShouldContain("NATS_URL");
    }

    [Fact]
    public async Task With_a_credentials_file_that_does_not_exist_the_app_exits_with_an_error_naming_the_setting()
    {
        var (exitCode, error) = await RunAppAsync("nats://localhost:4222", "/no/such/file.creds");

        exitCode.ShouldBe(1);
        error.ShouldContain("NATS_CREDS_FILE");
        error.ShouldContain("/no/such/file.creds");
    }

    private static async Task<(int ExitCode, string Error)> RunAppAsync(string natsUrl, string credentialsFile)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Redeliver.dll")])
        {
            RedirectStandardError = true,
            Environment =
            {
                ["NATS_URL"] = natsUrl,
                ["NATS_CREDS_FILE"] = credentialsFile,
                ["ASPNETCORE_URLS"] = "http://127.0.0.1:0"
            }
        };
        using var app = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var error = await app.StandardError.ReadToEndAsync(timeout.Token);
            await app.WaitForExitAsync(timeout.Token);
            return (app.ExitCode, error);
        }
        finally
        {
            app.Kill();
        }
    }
}
