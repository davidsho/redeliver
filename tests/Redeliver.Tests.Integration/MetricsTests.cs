using System.Globalization;
using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>The metrics of an app that works. Each test has streams of its own, because the counters never reset.</summary>
public sealed class MetricsTests : IClassFixture<AppWithMetrics>, IAsyncLifetime
{
    private readonly AppWithMetrics _fixture;
    private readonly Browser _browser;
    private readonly Services _services;
    private readonly Scraper _scraper;

    public MetricsTests(AppWithMetrics fixture)
    {
        _fixture = fixture;
        _browser = new Browser(fixture.App);
        _services = new Services(fixture.App.Nats);
        _scraper = fixture.CreateScraper();
    }

    public async ValueTask InitializeAsync()
    {
        await _fixture.Postgres.QueryAsync("""TRUNCATE "Failures" """);
        await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);
        await _scraper.WaitForAsync("redeliver_capture_running", 1);
    }

    public async ValueTask DisposeAsync()
    {
        _scraper.Dispose();
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task Failures_are_counted_for_each_consumer_and_leave_the_open_ones_when_they_are_dealt_with()
    {
        const string open = """redeliver_open_failures{stream="COUNTED",consumer="billing"}""";
        const string captured = """redeliver_captured_failures_total{stream="COUNTED",consumer="billing"}""";
        const string openInOther = """redeliver_open_failures{stream="COUNTED",consumer="shipping"}""";
        var list = new FailureList(_browser);
        await _services.CreateStreamAsync("COUNTED");
        await _services.AddConsumerAsync("COUNTED", "billing");
        await _services.AddConsumerAsync("COUNTED", "shipping");
        await _services.PublishAsync("COUNTED.a", [1]);
        await _services.PublishAsync("COUNTED.b", [2]);

        await _services.TerminateNextAsync("COUNTED", "billing");
        await _services.TerminateNextAsync("COUNTED", "billing");
        await _services.TerminateNextAsync("COUNTED", "shipping");
        var failures = await list.WaitForCountAsync(3, FailureList.TimeToAppear);
        var metrics = await _scraper.ReadAsync();

        metrics.ShouldContainKeyAndValue(open, 2);
        metrics.ShouldContainKeyAndValue(openInOther, 1);
        metrics.ShouldContainKeyAndValue(captured, 2);
        metrics.Where(metric => metric.Key.StartsWith("redeliver_open_failures", StringComparison.Ordinal))
            .Select(metric => (metric.Key, metric.Value))
            .ShouldBe(
                (await list.ReadCountsAsync()).Select(count =>
                    ($$"""redeliver_open_failures{stream="{{count.Stream}}",consumer="{{count.Consumer}}"}""",
                        (double)count.Count)),
                ignoreOrder: true);

        foreach (var failure in failures.Where(failure => failure.Consumer == "billing"))
        {
            (await list.DiscardAsync(failure.Id)).Status.ShouldBe(HttpStatusCode.NoContent);
        }

        metrics = await _scraper.ReadAsync();
        metrics.ShouldNotContainKey(open);
        metrics.ShouldContainKeyAndValue(openInOther, 1);
        metrics.ShouldContainKeyAndValue(captured, 2);
    }

    /// <summary>
    /// The whole answer, because anyone who can reach the port can read it, so nothing else may be in it. It must hold
    /// nothing of the message, nor who dealt with it.
    /// </summary>
    [Fact]
    public async Task The_answer_is_in_the_Prometheus_format_and_holds_only_streams_consumers_and_numbers()
    {
        await _services.CreateStreamAsync("WHOLE");
        await _services.AddConsumerAsync("WHOLE", "worker");
        await _services.PublishAsync("WHOLE.secret-subject", "secret-body"u8.ToArray(), new() { ["Secret"] = "header" });
        await _services.TerminateNextAsync("WHOLE", "worker", "secret-reason");
        await _scraper.WaitForAsync("""redeliver_open_failures{stream="WHOLE",consumer="worker"}""", 1);

        using var answer = await _scraper.SendAsync(HttpMethod.Get, "/metrics");
        var text = await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        answer.Content.Headers.ContentType!.ToString().ShouldBe("text/plain; version=0.0.4; charset=utf-8");
        // The other tests' consumers stay in the counter.
        var lines = text.Split('\n').Where(line => !line.Contains("stream=") || line.Contains("WHOLE")).ToList();
        var lastCaptured = lines.Single(
            line => line.StartsWith("redeliver_last_captured_failure_timestamp_seconds{", StringComparison.Ordinal));
        var time = long.Parse(lastCaptured.Split(' ')[1], CultureInfo.InvariantCulture);
        DateTimeOffset.FromUnixTimeSeconds(time).ShouldBe(_fixture.App.Clock.GetUtcNow(), TimeSpan.FromMinutes(1));
        string.Join('\n', lines)
            .ShouldBe(
                $$"""
                # HELP redeliver_nats_connected Whether Redeliver can use NATS, with JetStream.
                # TYPE redeliver_nats_connected gauge
                redeliver_nats_connected 1
                # HELP redeliver_database_connected Whether Redeliver can use its database.
                # TYPE redeliver_database_connected gauge
                redeliver_database_connected 1
                # HELP redeliver_capture_running Whether Redeliver is capturing new failures.
                # TYPE redeliver_capture_running gauge
                redeliver_capture_running 1
                # HELP redeliver_captured_failures_total Failures captured since Redeliver started.
                # TYPE redeliver_captured_failures_total counter
                redeliver_captured_failures_total{stream="WHOLE",consumer="worker"} 1
                # HELP redeliver_last_captured_failure_timestamp_seconds When Redeliver last captured a failure.
                # TYPE redeliver_last_captured_failure_timestamp_seconds gauge
                redeliver_last_captured_failure_timestamp_seconds{stream="WHOLE",consumer="worker"} {{time}}
                # HELP redeliver_open_failures Open failures. Left out while they can't be read from the database.
                # TYPE redeliver_open_failures gauge
                redeliver_open_failures{stream="WHOLE",consumer="worker"} 1

                """);
    }

    /// <summary>The README's example alert fires for each new failure only if this time moves on.</summary>
    [Fact]
    public async Task A_later_failure_moves_the_time_of_the_last_one_on()
    {
        const string captured = """redeliver_captured_failures_total{stream="LATER",consumer="worker"}""";
        const string last = """redeliver_last_captured_failure_timestamp_seconds{stream="LATER",consumer="worker"}""";
        await _services.CreateStreamAsync("LATER");
        await _services.AddConsumerAsync("LATER", "worker");
        await _services.PublishAsync("LATER.a", [1]);
        await _services.PublishAsync("LATER.b", [2]);
        await _services.TerminateNextAsync("LATER", "worker");
        var first = (await _scraper.WaitForAsync(captured, 1))[last];

        _fixture.App.Clock.Advance(TimeSpan.FromMinutes(1));
        await _services.TerminateNextAsync("LATER", "worker");

        (await _scraper.WaitForAsync(captured, 2))[last].ShouldBeGreaterThanOrEqualTo(first + 60);
    }

    [Fact]
    public async Task A_name_with_characters_that_the_format_uses_itself_is_escaped()
    {
        await _fixture.AddFailureAsync("""A"B\C""", "any.subject");

        (await _scraper.ReadAsync())
            .ShouldContainKeyAndValue("""redeliver_open_failures{stream="A\"B\\C",consumer="consumer"}""", 1);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/failures")]
    [InlineData("/health/live")]
    [InlineData("/api/connection")]
    [InlineData("/api/failures")]
    public async Task The_metrics_port_serves_nothing_else(string address)
    {
        using var answer = await _scraper.SendAsync(HttpMethod.Get, address);

        answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_port_of_the_page_does_not_serve_the_scraper() =>
        (await _browser.SendAsync(HttpMethod.Get, "/metrics")).Status.ShouldBe(HttpStatusCode.NotFound);
}
