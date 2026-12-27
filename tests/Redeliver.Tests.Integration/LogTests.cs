using System.Net;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What someone sees in the log. check-image.sh checks the same of the container image's first start.</summary>
public sealed class LogTests
{
    private const string NatsCategory = "Redeliver.ConnectionCheck";
    private const string PostgresCategory = "Redeliver.DatabaseCheck";

    [Fact]
    public async Task A_first_start_before_its_servers_are_ready_logs_no_problems()
    {
        await using var postgres = await PostgresServer.CreateStoppedAsync();
        await using var app = await StartWithoutNatsAsync(postgres.ConnectionString);
        await AskRepeatedlyAsync(app);

        await postgres.StartAsync();
        await app.Nats.StartAsync(NatsServer.WithJetStream);
        await app.WaitForLogAsync(NatsCategory, entry => entry.Message == "Connected to NATS");
        await app.WaitForLogAsync(PostgresCategory, entry => entry.Message == "Connected to PostgreSQL");
        await app.ReadSetupCodeAsync();

        Problems(app).ShouldBeEmpty();
        app.Log.Count(entry => entry.Message == "Waiting for NATS").ShouldBe(1);
        app.Log.Count(entry => entry.Message == "Waiting for PostgreSQL").ShouldBe(1);
    }

    [Fact]
    public async Task Servers_that_are_not_there_after_30_seconds_are_logged_once_each_with_the_cause()
    {
        await using var app = await StartWithoutNatsAsync(PostgresServer.Unreachable);
        await AskRepeatedlyAsync(app);
        Problems(app).ShouldBeEmpty();

        app.Clock.Advance(RedeliverApp.TimeForServersToStart);
        await AskRepeatedlyAsync(app);

        var problems = app.Log.Where(entry => entry.Level >= LogLevel.Warning).ToList();
        problems.Select(entry => entry.Category).ShouldBe([NatsCategory, PostgresCategory], ignoreOrder: true);
        problems.Single(entry => entry.Category == NatsCategory).Exception!.Message.ShouldContain(app.Nats.Url);
        problems.Single(entry => entry.Category == PostgresCategory).Exception!.ToString()
            .ShouldContain("Failed to connect to 127.0.0.1:1");
    }

    /// <summary>A cluster accepts connections before its servers have agreed on which of them leads JetStream.</summary>
    [Fact]
    public async Task A_cluster_whose_JetStream_is_not_ready_yet_is_only_a_problem_after_30_seconds()
    {
        const string withoutTheOtherServers =
            """
            server_name: first
            jetstream: enabled
            cluster { name: test, listen: "127.0.0.1:6222", routes: ["nats://127.0.0.1:1", "nats://127.0.0.1:2"] }
            """;
        await using var app = new RedeliverApp(await NatsServer.StartNewWithConfigAsync(withoutTheOtherServers));
        (await app.WaitForConnectionStateAsync("jetStreamNotAvailable")).State.ShouldBe("jetStreamNotAvailable");
        await app.WaitForLogAsync(NatsCategory, entry => entry.Message == "Waiting for NATS");
        // Long enough for everything that uses NATS to have failed.
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
        Problems(app).ShouldBeEmpty();

        app.Clock.Advance(RedeliverApp.TimeForServersToStart);

        await app.WaitForLogAsync(NatsCategory, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task A_server_that_is_lost_is_logged_at_once_and_so_is_its_return()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        // Reading the log starts the app without sending it a request, and nothing here sends one.
        await app.WaitForLogAsync(NatsCategory, IsConnected);
        await app.WaitForLogAsync(PostgresCategory, IsConnected);
        // By then it has prepared the database, which would otherwise log that it was interrupted.
        await app.ReadSetupCodeAsync();

        await app.Nats.StopAsync();
        await postgres.StopAsync();
        await app.WaitForLogAsync(
            NatsCategory, entry => IsProblem(entry) && entry.Exception!.Message.Contains(app.Nats.Url));
        await app.WaitForLogAsync(PostgresCategory, IsProblem);

        await app.Nats.StartAsync(NatsServer.WithJetStream);
        await postgres.StartAsync();
        await app.WaitForLogAsync(NatsCategory, _ => app.Log.Count(IsNatsConnected) == 2);
        await app.WaitForLogAsync(PostgresCategory, _ => app.Log.Count(IsPostgresConnected) == 2);

        // The NATS client can add one that repeats what NATS said as it stopped.
        app.Log.Where(entry => entry.Level >= LogLevel.Warning && entry.Category!.StartsWith("Redeliver", StringComparison.Ordinal))
            .Select(entry => entry.Category).Distinct()
            .ShouldBe([NatsCategory, PostgresCategory], ignoreOrder: true, "nothing else should log the same losses");

        static bool IsProblem(FakeLogRecord entry) => entry.Level == LogLevel.Warning && entry.Exception is not null;
        static bool IsConnected(FakeLogRecord entry) => entry.Message.StartsWith("Connected to", StringComparison.Ordinal);
        static bool IsNatsConnected(FakeLogRecord entry) => entry.Category == NatsCategory && IsConnected(entry);
        static bool IsPostgresConnected(FakeLogRecord entry) => entry.Category == PostgresCategory && IsConnected(entry);
    }

    [Fact]
    public async Task Requests_add_nothing_to_the_log_unless_they_fail_unexpectedly()
    {
        var fixture = new AppWithAdmin();
        await using var _ = fixture;
        await fixture.InitializeAsync();
        using var browser = new Browser(fixture.App);
        var before = fixture.App.Log.Count;

        // The page asks this before anyone has signed in, so the refusal is expected.
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        foreach (var address in new[] { "/", "/health/live", "/health/ready", "/api/connection", "/api/failures" })
        {
            (await browser.SendAsync(HttpMethod.Get, address)).Status.ShouldBe(HttpStatusCode.OK, address);
        }

        fixture.App.Log.Skip(before).Select(entry => $"{entry.Category}: {entry.Message}").ShouldBeEmpty();

        // Redeliver doesn't expect a role it doesn't know, so nothing of its own handles this.
        await fixture.Postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Unknown'""");
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.InternalServerError);

        fixture.App.Log.ShouldContain(entry =>
            entry.Category == "Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware"
            && entry.Level == LogLevel.Error && entry.Exception != null);
    }

    [Fact]
    public async Task A_setting_brings_the_request_lines_back()
    {
        await using var app = await RedeliverApp.StartNewAsync();
        await using var configured = app.WithWebHostBuilder(
            builder => builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Information"));
        using var client = configured.CreateClient();

        await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        configured.Services.GetFakeLogCollector().GetSnapshot()
            .ShouldContain(entry => entry.Message.Contains("GET http://localhost/health/live"));
    }

    private static async Task<RedeliverApp> StartWithoutNatsAsync(string postgres)
    {
        var app = await RedeliverApp.StartNewAsync(postgres);
        await app.Nats.StopAsync();
        return app;
    }

    /// <summary>Asks until both servers have been checked several times.</summary>
    private static async Task AskRepeatedlyAsync(RedeliverApp app)
    {
        for (var asked = 0; asked < 5; asked++)
        {
            var connections = await app.ReadConnectionsAsync(TestContext.Current.CancellationToken);
            connections.Nats.State.ShouldBe("notConnected");
            connections.Database.State.ShouldBe("notAvailable");
        }
    }

    private static IEnumerable<string> Problems(RedeliverApp app) =>
        app.Log.Where(entry => entry.Level >= LogLevel.Warning).Select(entry => $"{entry.Category}: {entry.Message}");
}
