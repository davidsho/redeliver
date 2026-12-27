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
