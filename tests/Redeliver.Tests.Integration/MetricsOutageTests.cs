using Microsoft.Extensions.Logging;

using Npgsql;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What the metrics say while Redeliver can't use a server.</summary>
public sealed class MetricsOutageTests
{
    private const string Capture = "redeliver_capture_running";
    private const string Nats = "redeliver_nats_connected";
    private const string Database = "redeliver_database_connected";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_the_database_the_open_failures_are_left_out_and_return_with_it(bool isFrozen)
    {
        const string open = """redeliver_open_failures{stream="ORDERS",consumer="billing"}""";
        const string captured = """redeliver_captured_failures_total{stream="ORDERS",consumer="billing"}""";
        await using var postgres = await PostgresServer.StartNewAsync();
        var port = FreePort.Find();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString, metricsPort: port);
        await app.ReadSetupCodeAsync();
        using var scraper = new Scraper(port);
        await scraper.WaitForAsync(Capture, 1);
        await using var services = new Services(app.Nats);
        await services.CreateStreamAsync("ORDERS");
        await services.AddConsumerAsync("ORDERS", "billing");
        await services.PublishAsync("ORDERS.a", [1]);
        await services.TerminateNextAsync("ORDERS", "billing");
        (await scraper.WaitForAsync(open, 1)).ShouldContainKeyAndValue(Database, 1);

        await (isFrozen ? postgres.FreezeAsync() : postgres.StopAsync());

        // The second time too, because the first may have left something waiting.
        for (var asked = 0; asked < 2; asked++)
        {
            var during = await scraper.ReadAsync();
            during.ShouldContainKeyAndValue(Database, 0);
            during.ShouldContainKeyAndValue(Nats, 1);
            during.ShouldContainKeyAndValue(captured, 1);
            during.Keys.ShouldNotContain(metric => metric.StartsWith("redeliver_open_failures", StringComparison.Ordinal));
        }

        await scraper.WaitForAsync(Capture, 0);
        await (isFrozen ? postgres.ThawAsync() : postgres.StartAsync());
        (await scraper.WaitForAsync(open, 1)).ShouldContainKeyAndValue(Database, 1);
        await scraper.WaitForAsync(Capture, 1);
    }

    [Fact]
    public async Task If_only_the_open_failures_cannot_be_read_they_are_left_out_and_the_log_says_why_once()
    {
        const string open = """redeliver_open_failures{stream="ORDERS",consumer="consumer"}""";
        await using var fixture = new AppWithMetrics();
        await fixture.InitializeAsync();
        await fixture.AddFailureAsync("ORDERS", "ORDERS.a");
        using var scraper = fixture.CreateScraper();
        await scraper.WaitForAsync(open, 1);

        // Whoever upgrades or repairs a table locks it like this.
        var locking = fixture.Postgres.QueryAsync("""BEGIN; LOCK TABLE "Failures"; SELECT pg_sleep(60)""");
        while (!await fixture.Postgres.IsSleepingAsync())
        {
            locking.IsCompleted.ShouldBeFalse();
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        for (var asked = 0; asked < 2; asked++)
        {
            var during = await scraper.ReadAsync();
            during.ShouldContainKeyAndValue(Database, 1);
            during.ShouldNotContainKey(open);
        }

        await fixture.Postgres.CancelSleepAsync();
        await Should.ThrowAsync<PostgresException>(locking);
        await scraper.WaitForAsync(open, 1);
        var problem = fixture.App.Log
            .Where(entry => entry.Category == "Redeliver.Metrics.MetricsReader").ShouldHaveSingleItem();
        problem.Level.ShouldBe(LogLevel.Warning);
        problem.Exception!.Message.ShouldContain("4 seconds");
    }

    [Fact]
    public async Task The_open_failures_return_soon_after_the_network_lost_the_connection_that_counted_them()
    {
        const string open = """redeliver_open_failures{stream="ORDERS",consumer="consumer"}""";
        await using var postgres = await PostgresServer.StartNewAsync();
        var address = new NpgsqlConnectionStringBuilder(postgres.ConnectionString);
        using var network = new LossyNetwork(address.Port);
        address.Port = network.Port;
        var port = FreePort.Find();
        await using var app = await RedeliverApp.StartNewAsync(address.ConnectionString, metricsPort: port);
        await app.ReadSetupCodeAsync();
        await postgres.Database.QueryAsync(
            """
            INSERT INTO "Failures"
                ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt")
            VALUES ('1', 'Terminated', 'ORDERS', 'consumer', 1, 1, now())
            """);
        using var scraper = new Scraper(port);
        await scraper.WaitForAsync(open, 1);

        network.LosesDataAfter = "GROUP BY";
        (await scraper.ReadAsync()).ShouldNotContainKey(open);
        network.LosesDataAfter = null;
        network.LosesData = false;

        await scraper.WaitForAsync(open, 1);
    }

    [Fact]
    public async Task Without_NATS_the_open_failures_are_still_there()
    {
        const string open = """redeliver_open_failures{stream="ORDERS",consumer="consumer"}""";
        await using var fixture = new AppWithMetrics();
        await fixture.InitializeAsync();
        await fixture.AddFailureAsync("ORDERS", "ORDERS.a");
        using var scraper = fixture.CreateScraper();
        (await scraper.WaitForAsync(open, 1)).ShouldContainKeyAndValue(Nats, 1);

        await fixture.App.Nats.FreezeAsync();

        var during = await scraper.WaitForAsync(Nats, 0);
        during.ShouldContainKeyAndValue(Database, 1);
        during.ShouldContainKeyAndValue(open, 1);
        await scraper.WaitForAsync(Capture, 0);
    }
}
