using Microsoft.Extensions.Logging;

using NATS.NKeys;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// The ways to sign in other than a credentials file. Each server also refuses an app that doesn't sign in that way,
/// which shows that the server requires it.
/// </summary>
public sealed class NatsSignInTests
{
    private const string Username = "mia";
    private const string Password = "p@ss/w:rd,#1%";
    private const string Token = "t@ken/f:r,#2%";
    private const string PasswordConfig =
        $$"""
          jetstream: enabled
          authorization { user: "{{Username}}", password: "{{Password}}" }
          """;
    private const string TokenConfig =
        $$"""
          jetstream: enabled
          authorization { token: "{{Token}}" }
          """;

    [Fact]
    public async Task The_app_signs_in_with_an_NKey_seed_from_a_file()
    {
        var key = KeyPair.CreatePair(PrefixByte.User);
        await using var server = await NatsServer.StartNewWithConfigAsync(
            $$"""
              jetstream: enabled
              authorization { users: [ { nkey: {{key.GetPublicKey()}} } ] }
              """);
        using var seedFile = new TemporaryFile($"{key.GetSeed()}\n");

        await ShouldBeRefusedAsync(server, new NatsFiles(), "Authorization Violation");
        await ShouldConnectAsync(server, new NatsFiles(NKey: seedFile.Path));
    }

    [Fact]
    public async Task The_app_trusts_a_server_only_with_the_authority_that_signed_its_certificate()
    {
        using var certificates = new Certificates();
        using var otherCertificates = new Certificates();
        await using var server = await StartWithTlsAsync(certificates);
        using var authority = new TemporaryFile(certificates.Authority);
        using var otherAuthority = new TemporaryFile(otherCertificates.Authority);

        await ShouldBeRefusedAsync(server, new NatsFiles(), "certificate");
        await ShouldBeRefusedAsync(server, new NatsFiles(Authority: otherAuthority.Path), "certificate");
        await ShouldConnectAsync(server, new NatsFiles(Authority: authority.Path));
    }

    [Fact]
    public async Task The_app_signs_in_with_a_client_certificate()
    {
        using var certificates = new Certificates();
        await using var server = await StartWithTlsAsync(
            certificates,
            tls: "verify_and_map: true",
            other: """authorization { users: [ { user: "CN=redeliver" } ] }""");
        var (certificate, key) = certificates.IssueForClient("CN=redeliver");
        using var authority = new TemporaryFile(certificates.Authority);
        using var certificateFile = new TemporaryFile(certificate);
        using var keyFile = new TemporaryFile(key);

        await ShouldBeRefusedAsync(server, new NatsFiles(Authority: authority.Path), "certificate required");
        await ShouldConnectAsync(server, new NatsFiles(null, authority.Path, certificateFile.Path, keyFile.Path));
    }

    [Theory]
    [InlineData(PasswordConfig, "mia:p%40ss%2Fw%3Ard%2C%231%25")]
    [InlineData(TokenConfig, "t%40ken%2Ff%3Ar%2C%232%25")]
    public async Task The_app_signs_in_with_what_the_address_holds(string config, string signIn)
    {
        await using var server = await NatsServer.StartNewWithConfigAsync(config);

        await ShouldBeRefusedAsync(server, new NatsFiles(), "Authorization Violation");
        await ShouldConnectAsync(server, new NatsFiles(), WithSignIn(server, signIn));
        // Only the first of several servers has to hold it, but the others can repeat it.
        await ShouldConnectAsync(
            server, new NatsFiles(), $"{WithSignIn(server, signIn)},{server.Url},{WithSignIn(server, signIn)}");
    }

    [Theory]
    [InlineData("secret-user:secret-password")]
    [InlineData("secret-token")]
    [InlineData(":secret-password")]
    public async Task What_the_address_holds_to_sign_in_never_appears_in_the_log_or_on_the_page(string signIn)
    {
        // The server refuses it, because that is when the log says most.
        await using var server = await NatsServer.StartNewWithConfigAsync(PasswordConfig);
        await using var app = new RedeliverApp(server, natsUrl: WithSignIn(server, signIn));
        await using var verbose = app.WithWebHostBuilder(
            builder => builder.UseSetting("Logging:LogLevel:Default", "Trace"));
        using var client = verbose.CreateClient();

        var answer = await client.GetStringAsync("/api/connection", TestContext.Current.CancellationToken);
        app.Clock.Advance(RedeliverApp.TimeForServersToStart);
        answer += await client.GetStringAsync("/api/connection", TestContext.Current.CancellationToken);

        var log = verbose.Services.GetFakeLogCollector().GetSnapshot()
            .Select(entry => $"{entry.Message} {entry.Exception}").ToList();
        log.ShouldContain(entry => entry.Contains("Authorization Violation", StringComparison.OrdinalIgnoreCase));
        log.ShouldContain(entry => entry.Contains(server.Url));
        log.ShouldNotContain(entry => entry.Contains("secret-"));
        answer.ShouldContain("notConnected");
        answer.ShouldNotContain("secret-");
    }

    private static string WithSignIn(NatsServer server, string signIn) =>
        server.Url.Replace("nats://", $"nats://{signIn}@", StringComparison.Ordinal);

    private static async Task ShouldConnectAsync(NatsServer server, NatsFiles files, string? url = null)
    {
        var app = new RedeliverApp(server, natsUrl: url, natsFiles: files);

        (await app.WaitForConnectionStateAsync("connected")).State.ShouldBe("connected");

        await app.StopAsync();
    }

    /// <summary>Checks that the log says why too, once.</summary>
    private static async Task ShouldBeRefusedAsync(NatsServer server, NatsFiles files, string reason)
    {
        var app = new RedeliverApp(server, natsFiles: files);

        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Nats.State.ShouldBe("notConnected");
        app.Clock.Advance(RedeliverApp.TimeForServersToStart);
        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Nats.State.ShouldBe("notConnected");
        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Nats.State.ShouldBe("notConnected");
        var problem = app.Log
            .Where(entry => entry.Level >= LogLevel.Warning && entry.Category != "Redeliver.DatabaseCheck")
            .ShouldHaveSingleItem();
        problem.Category.ShouldBe("Redeliver.ConnectionCheck");
        problem.Exception!.ToString().ShouldContain(reason, Case.Insensitive);

        await app.StopAsync();
    }

    private static Task<NatsServer> StartWithTlsAsync(Certificates certificates, string tls = "", string other = "")
    {
        var (certificate, key) = certificates.IssueForServer();
        return NatsServer.StartNewWithConfigAsync(
            $$"""
              jetstream: enabled
              tls {
                cert_file: "/tmp/server.crt"
                key_file: "/tmp/server.key"
                ca_file: "/tmp/ca.crt"
                {{tls}}
              }
              {{other}}
              """,
            ("/tmp/server.crt", certificate),
            ("/tmp/server.key", key),
            ("/tmp/ca.crt", certificates.Authority));
    }
}
