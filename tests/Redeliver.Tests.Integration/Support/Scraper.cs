using System.Diagnostics;
using System.Globalization;
using System.Net;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Asks for the metrics as Prometheus does: from their own port, without signing in.</summary>
public sealed class Scraper(int port) : IDisposable
{
    /// <summary>However its servers are, Redeliver must answer this soon.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(5);

    /// <summary>How long capture can take to notice that a server has gone, and the app to open the port.</summary>
    private static readonly TimeSpan TimeToChange = TimeSpan.FromSeconds(15);

    private readonly HttpClient _client = new() { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string address) =>
        _client.SendAsync(new HttpRequestMessage(method, address), Cancellation);

    /// <summary>Returns the whole answer, and fails if it takes too long.</summary>
    public async Task<string> ReadTextAsync()
    {
        var asked = Stopwatch.StartNew();
        using var answer = await SendAsync(HttpMethod.Get, "/metrics");
        var text = await answer.Content.ReadAsStringAsync(Cancellation);
        asked.Elapsed.ShouldBeLessThan(TimeToAnswer);
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        return text;
    }

    /// <summary>Returns each value by its name and labels, exactly as they are written.</summary>
    public async Task<IReadOnlyDictionary<string, double>> ReadAsync() =>
        (await ReadTextAsync())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith('#'))
            .ToDictionary(
                line => line[..line.LastIndexOf(' ')],
                line => double.Parse(line[(line.LastIndexOf(' ') + 1)..], CultureInfo.InvariantCulture));

    /// <summary>Asks again until the metric has the value or the time has passed. Returns the last answer.</summary>
    public async Task<IReadOnlyDictionary<string, double>> WaitForAsync(string metric, double value)
    {
        var waited = Stopwatch.StartNew();
        var metrics = await ReadIfListeningAsync();
        while (metrics.GetValueOrDefault(metric, double.NaN) != value && waited.Elapsed < TimeToChange)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
            metrics = await ReadIfListeningAsync();
        }

        metrics.ShouldContainKeyAndValue(metric, value);
        return metrics;
    }

    public void Dispose() => _client.Dispose();

    /// <summary>The app opens the port just after the page's own, so it may not be there yet.</summary>
    private async Task<IReadOnlyDictionary<string, double>> ReadIfListeningAsync()
    {
        IReadOnlyDictionary<string, double> metrics = new Dictionary<string, double>();
        try
        {
            metrics = await ReadAsync();
        }
        catch (HttpRequestException problem) when (problem.HttpRequestError == HttpRequestError.ConnectionError)
        {
            // Not yet.
        }

        return metrics;
    }
}
