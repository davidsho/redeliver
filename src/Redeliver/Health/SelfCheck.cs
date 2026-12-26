using System.Net;

namespace Redeliver.Health;

/// <summary>
/// Asks the app that runs in the same container whether it answers. Docker runs this, because the image holds no other
/// tool that could ask.
/// </summary>
public static class SelfCheck
{
    public const string Argument = "check-health";

    /// <summary>Less than the time Docker gives the whole command, so that Docker can show why it failed.</summary>
    private static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(5);

    /// <summary>Returns the exit code that Docker expects: 0 if the app is healthy and 1 if it isn't.</summary>
    public static async Task<int> RunAsync(IConfiguration configuration)
    {
        var exitCode = 0;
        try
        {
            // Without the proxy that the container may use, which couldn't reach the app by this address.
            using var handler = new HttpClientHandler { UseProxy = false };
            using var client = new HttpClient(handler) { Timeout = TimeToAnswer };
            using var answer = await client.GetAsync(new Uri(FindAddress(configuration), HealthEndpoints.Live));
            answer.EnsureSuccessStatusCode();
        }
        catch (Exception problem) when (
            problem is HttpRequestException or TaskCanceledException or InvalidSettingException)
        {
            await Console.Error.WriteLineAsync($"Redeliver is not healthy: {problem.Message}");
            exitCode = 1;
        }

        return exitCode;
    }

    /// <summary>Reads the settings that tell the app where to listen, which ASP.NET Core uses in this order too.</summary>
    private static Uri FindAddress(IConfiguration configuration)
    {
        var addresses = configuration[WebHostDefaults.ServerUrlsKey] is { Length: > 0 } urls
            ? Split(urls)
            : Split(configuration[WebHostDefaults.HttpPortsKey]).Select(port => $"http://*:{port}");
        var address = addresses.FirstOrDefault(
            address => address.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

        return address is null
            ? throw new InvalidSettingException(
                "neither ASPNETCORE_URLS nor ASPNETCORE_HTTP_PORTS holds an HTTP address, so it can't be checked.")
            : ToReachableUri(BindingAddress.Parse(address));
    }

    private static string[] Split(string? setting) =>
        (setting ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// The app listens on this machine's own address, unless it was given another IP address. It takes any name except
    /// localhost to mean every address.
    /// </summary>
    private static Uri ToReachableUri(BindingAddress address)
    {
        var isOneAddress = IPAddress.TryParse(address.Host, out var ip)
            && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any);
        return new UriBuilder(
            Uri.UriSchemeHttp, isOneAddress ? address.Host : IPAddress.Loopback.ToString(), address.Port).Uri;
    }
}
