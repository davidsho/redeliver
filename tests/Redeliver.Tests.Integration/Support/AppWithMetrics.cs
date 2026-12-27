namespace Redeliver.Tests.Integration.Support;

/// <summary>An app that offers metrics, with an Admin already set up.</summary>
public sealed class AppWithMetrics : AppWithAdmin
{
    /// <summary>What METRICS_PORT is set to.</summary>
    protected override int? MetricsPort { get; } = FreePort.Find();

    /// <summary>Asks for the metrics. Whoever asks for it disposes of it.</summary>
    public Scraper CreateScraper() => new(MetricsPort!.Value);
}
