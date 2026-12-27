using System.Reflection;
using System.Runtime.Versioning;

using Microsoft.Extensions.Configuration;

using Redeliver.Metrics;
using Redeliver.SingleSignOn;
using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Runs the built app as its own process, because the exit code and message are what matter.</summary>
public sealed class SettingsTests
{
    private static readonly (string Setting, string Value)[] SingleSignOn =
    [
        ("OIDC_AUTHORITY", "https://login.example.com"),
        ("OIDC_CLIENT_ID", "redeliver"),
        ("OIDC_CLIENT_SECRET", "secret-value")
    ];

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
    [InlineData("NATS_NKEY_FILE")]
    [InlineData("NATS_CA_FILE")]
    [InlineData("NATS_CERT_FILE")]
    [InlineData("NATS_KEY_FILE")]
    public async Task With_a_file_to_sign_in_that_does_not_exist_the_app_exits_with_an_error_naming_the_setting(
        string setting)
    {
        using var certificates = new Certificates();
        var (certificate, key) = certificates.IssueForClient("CN=redeliver");
        using var certificateFile = new TemporaryFile(certificate);
        using var keyFile = new TemporaryFile(key);
        // The certificate and its key need each other, so the one that isn't missing is there.
        (string Setting, string Value)[] others = setting switch
        {
            "NATS_CERT_FILE" => [("NATS_KEY_FILE", keyFile.Path)],
            "NATS_KEY_FILE" => [("NATS_CERT_FILE", certificateFile.Path)],
            _ => []
        };

        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "", others: [(setting, "/no/such/file"), .. others]);

        exitCode.ShouldBe(1);
        error.ShouldContain($"{setting} is set to a file Redeliver can't read");
        error.ShouldContain("/no/such/file");
    }

    [Theory]
    [InlineData("", "NATS_NKEY_FILE")]
    [InlineData("SU", "NATS_NKEY_FILE")]
    [InlineData("SUsecret", "NATS_NKEY_FILE")]
    [InlineData("secret", "NATS_CA_FILE")]
    [InlineData("secret", "NATS_CERT_FILE", "NATS_KEY_FILE")]
    public async Task With_a_file_to_sign_in_that_holds_something_else_the_app_exits_with_an_error_naming_the_setting(
        string text, params string[] settings)
    {
        using var file = new TemporaryFile(text);

        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "",
            others: [.. settings.Select(setting => (setting, file.Path))]);

        exitCode.ShouldBe(1);
        error.ShouldStartWith("Redeliver ");
        settings.ShouldAllBe(setting => error.Contains(setting));
        error.ShouldNotContain("secret");
    }

    [Fact]
    public async Task With_the_key_of_another_certificate_the_app_exits_with_an_error_naming_both_settings()
    {
        using var certificates = new Certificates();
        using var certificateFile = new TemporaryFile(certificates.IssueForClient("CN=redeliver").Certificate);
        using var keyFile = new TemporaryFile(certificates.IssueForClient("CN=redeliver").Key);

        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "",
            others: [("NATS_CERT_FILE", certificateFile.Path), ("NATS_KEY_FILE", keyFile.Path)]);

        exitCode.ShouldBe(1);
        error.ShouldContain("NATS_CERT_FILE and NATS_KEY_FILE");
    }

    [Theory]
    [InlineData("NATS_CERT_FILE", "NATS_KEY_FILE")]
    [InlineData("NATS_KEY_FILE", "NATS_CERT_FILE")]
    public async Task With_only_one_of_the_certificate_and_its_key_the_app_exits_with_an_error_naming_the_other(
        string setting, string missing)
    {
        using var file = new TemporaryFile("");

        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "", others: (setting, file.Path));

        exitCode.ShouldBe(1);
        error.ShouldContain(setting);
        error.ShouldContain($"{missing} is not set");
    }

    [Fact]
    public async Task With_both_a_credentials_file_and_an_NKey_file_the_app_exits_with_an_error_naming_both()
    {
        using var file = new TemporaryFile("");

        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: file.Path, others: ("NATS_NKEY_FILE", file.Path));

        exitCode.ShouldBe(1);
        error.ShouldContain("NATS_CREDS_FILE");
        error.ShouldContain("NATS_NKEY_FILE");
    }

    [Theory]
    [InlineData("nats://user:secret@localhost:notaport")]
    [InlineData("nats://user:12/secret@localhost:4222")]
    [InlineData("nats://user:12#secret@localhost:4222")]
    [InlineData("nats://user:12#secret,more@localhost:4222")]
    [InlineData("nats://user:pass@secret,word@localhost:4222")]
    [InlineData("nats://localhost:4222,nats://user:secret@localhost:4223")]
    [InlineData("nats://user:secret@localhost:4222,nats://other:secret@localhost:4223")]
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
        var (exitCode, error) = await RunAppAsync("nats://localhost:4222", credentialsFile: "", others: (setting, "0"));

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
            "nats://localhost:4222", credentialsFile: "", others: ("ALLOWED_SUBJECTS", $"payments.>,{subject}"));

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
            "nats://localhost:4222", credentialsFile: "", others: ("METRICS_PORT", port));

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

    [Theory]
    [InlineData("OIDC_AUTHORITY")]
    [InlineData("OIDC_CLIENT_ID")]
    [InlineData("OIDC_CLIENT_SECRET")]
    public async Task With_only_some_settings_of_single_sign_on_the_app_exits_with_an_error_naming_the_missing_one(string missing)
    {
        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "",
            others: [.. SingleSignOn.Where(setting => setting.Setting != missing), ("OIDC_ADMIN", "admins")]);

        exitCode.ShouldBe(1);
        error.ShouldContain($"{missing} is not set");
        error.ShouldNotContain("secret-value");
    }

    [Fact]
    public async Task With_single_sign_on_that_gives_nobody_a_role_the_app_exits_with_an_error_naming_the_settings()
    {
        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "", others: [.. SingleSignOn, ("OIDC_ADMIN", " , ")]);

        exitCode.ShouldBe(1);
        error.ShouldContain("OIDC_VIEWER, OIDC_OPERATOR, OIDC_PUBLISHER, OIDC_ADMIN");
        error.ShouldNotContain("secret-value");
    }

    [Theory]
    [InlineData("login.example.com")]
    [InlineData("http://login.example.com")]
    [InlineData("ftp://login.example.com")]
    public async Task With_a_provider_that_has_no_secure_address_the_app_exits_with_an_error_naming_the_setting(string authority)
    {
        var (exitCode, error) = await RunAppAsync(
            "nats://localhost:4222", credentialsFile: "",
            others: [.. SingleSignOn.Skip(1), ("OIDC_AUTHORITY", authority), ("OIDC_ADMIN", "admins")]);

        exitCode.ShouldBe(1);
        error.ShouldContain("OIDC_AUTHORITY");
    }

    [Theory]
    [InlineData(null, "roles")]
    [InlineData("groups", "groups")]
    public void The_role_claim_is_roles_unless_it_is_set(string? claim, string expected)
    {
        var settings = SingleSignOn.Append(("OIDC_ADMIN", "admins")).Append(("OIDC_ROLE_CLAIM", claim!))
            .Select(setting => new KeyValuePair<string, string?>(setting.Item1, setting.Item2));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        SingleSignOnSettings.Read(configuration).Provider!.RoleClaim.ShouldBe(expected);
    }

    private static Task<(int ExitCode, string Error)> RunAppAsync(
        string natsUrl, string credentialsFile, string postgres = "Host=localhost", string retentionDays = "",
        string auditRetentionDays = "", params (string Setting, string Value)[] others) =>
        AppProcess.RunAsync(
            [],
            [
                ("NATS_URL", natsUrl),
                ("NATS_CREDS_FILE", credentialsFile),
                ("POSTGRES_CONNECTION_STRING", postgres),
                ("FAILURE_RETENTION_DAYS", retentionDays),
                ("AUDIT_RETENTION_DAYS", auditRetentionDays),
                ("ASPNETCORE_URLS", "http://127.0.0.1:0"),
                .. others
            ]);
}
