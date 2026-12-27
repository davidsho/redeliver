using System.Reflection;
using System.Runtime.Versioning;

using Microsoft.Extensions.Configuration;

using Redeliver.Metrics;
using Redeliver.Tests.Integration.Support;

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
    public async Task When_a_setting_stops_the_app_the_error_names_its_version()
    {
        var version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        var (_, error) = await RunAppAsync(natsUrl: "", credentialsFile: "");

        error.ShouldContain($"Redeliver {version} ");
    }

    [Fact]
    public async Task With_a_credentials_file_that_does_not_exist_the_app_exits_with_an_error_naming_the_setting()
    {
        var (exitCode, error) = await RunAppAsync("nats://localhost:4222", "/no/such/file.creds");

        exitCode.ShouldBe(1);
        error.ShouldContain("NATS_CREDS_FILE");
        error.ShouldContain("/no/such/file.creds");
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task With_a_credentials_file_it_may_not_read_the_app_exits_with_an_error_naming_the_setting()
    {
        using var credentialsFile = new TemporaryFile("credentials");
        File.SetUnixFileMode(credentialsFile.Path, UnixFileMode.None);

        var (exitCode, error) = await RunAppAsync("nats://localhost:4222", credentialsFile.Path);

        exitCode.ShouldBe(1);
        error.ShouldContain("NATS_CREDS_FILE");
    }

    [Theory]
    [InlineData("nats://user:secret@localhost:notaport")]
    [InlineData("http://user:secret@localhost:4222")]
    public async Task With_an_address_NATS_cannot_use_the_app_exits_with_an_error_naming_the_setting(string natsUrl)
    {
        var (exitCode, error) = await RunAppAsync(natsUrl, credentialsFile: "");

        exitCode.ShouldBe(1);
        error.ShouldContain("NATS_URL");
        error.ShouldNotContain("secret");
    }

    [Theory]
    [InlineData("")]
    [InlineData("postgres://redeliver:secret@localhost:5432/redeliver")]
    [InlineData("Host=localhost;Port=notaport;Password=secret")]
    [InlineData("Host=localhost;Pasword=secret")]
    [InlineData("Username=redeliver;Password=secret")]
    public async Task With_a_database_it_cannot_use_the_app_exits_with_an_error_naming_the_setting(string postgres)
    {
        var (exitCode, error) = await RunAppAsync("nats://localhost:4222", credentialsFile: "", postgres);

        exitCode.ShouldBe(1);
        error.ShouldContain("POSTGRES_CONNECTION_STRING");
        error.ShouldNotContain("secret");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("thirty")]
    [InlineData("99999")]
    public async Task With_a_retention_it_cannot_use_the_app_exits_with_an_error_naming_the_setting(string days)
    {
        var (exitCode, error) = await RunAppAsync("nats://localhost:4222", credentialsFile: "", retentionDays: days);
        var (auditExitCode, auditError) =
            await RunAppAsync("nats://localhost:4222", credentialsFile: "", auditRetentionDays: days);

        exitCode.ShouldBe(1);
        error.ShouldContain("FAILURE_RETENTION_DAYS");
        auditExitCode.ShouldBe(1);
        auditError.ShouldContain("AUDIT_RETENTION_DAYS");
    }

    [Theory]
    [InlineData("COPY_RETENTION_HOURS")]
    [InlineData("COPY_MAX_MB")]
    public async Task With_a_limit_for_copies_it_cannot_use_the_app_exits_with_an_error_naming_the_setting(string setting)
    {
        var (exitCode, error) = await RunAppAsync("nats://localhost:4222", credentialsFile: "", other: (setting, "0"));

        exitCode.ShouldBe(1);
        error.ShouldContain(setting);
    }

    [Theory]
    [InlineData("orders..paid")]
    [InlineData("orders.>.paid")]
    [InlineData("orders.eu*")]
    [InlineData("orders paid")]
    [InlineData(".orders")]
    public async Task With_an_allowed_subject_that_is_not_valid_the_app_exits_with_an_error_naming_it(string subject)
    {
        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "", other: ("ALLOWED_SUBJECTS", $"payments.>,{subject}"));

        exitCode.ShouldBe(1);
        error.ShouldContain("ALLOWED_SUBJECTS");
        error.ShouldContain($"\"{subject}\"");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("9090.5")]
    [InlineData("http")]
    public async Task With_a_metrics_port_that_is_not_a_port_the_app_exits_with_an_error_naming_the_setting(string port)
    {
        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "", other: ("METRICS_PORT", port));

        exitCode.ShouldBe(1);
        error.ShouldContain("METRICS_PORT");
    }

    /// <summary>The metrics need no sign-in, so nobody may get them without asking for them.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Without_a_metrics_port_there_are_no_metrics(string? port)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>("METRICS_PORT", port)]).Build();

        MetricsSettings.Read(configuration).Port.ShouldBeNull();
    }

    [Fact]
    public async Task With_the_port_of_the_page_as_metrics_port_the_app_exits_with_an_error_naming_the_setting()
    {
        var port = $"{FreePort.Find()}";
        var (exitCode, error) = await AppProcess.RunAsync(
            [],
            ("NATS_URL", "nats://localhost:4222"),
            ("POSTGRES_CONNECTION_STRING", PostgresServer.Unreachable),
            ("ASPNETCORE_HTTP_PORTS", port),
            ("METRICS_PORT", port));

        exitCode.ShouldBe(1);
        error.ShouldStartWith("Redeliver ");
        error.ShouldContain("METRICS_PORT");
    }

    private static Task<(int ExitCode, string Error)> RunAppAsync(
        string natsUrl, string credentialsFile, string postgres = "Host=localhost", string retentionDays = "",
        string auditRetentionDays = "", (string Setting, string Value)? other = null) =>
        AppProcess.RunAsync(
            [],
            [
                ("NATS_URL", natsUrl),
                ("NATS_CREDS_FILE", credentialsFile),
                ("POSTGRES_CONNECTION_STRING", postgres),
                ("FAILURE_RETENTION_DAYS", retentionDays),
                ("AUDIT_RETENTION_DAYS", auditRetentionDays),
                ("ASPNETCORE_URLS", "http://127.0.0.1:0"),
                .. other is null ? Array.Empty<(string, string)>() : [other.Value]
            ]);
}
