using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Redeliver.Tests.Integration.Support;

/// <summary>The real app, as Program.cs builds it, with a NATS server of its own.</summary>
public sealed class RedeliverApp(NatsServer nats, string credentialsFile = "") : WebApplicationFactory<Program>
{
    /// <summary>How soon the page must show that the connection was lost or is back.</summary>
    private static readonly TimeSpan TimeToNotice = TimeSpan.FromSeconds(10);

    public NatsServer Nats { get; } = nats;

    public static async Task<RedeliverApp> StartNewAsync() => new(await NatsServer.StartNewAsync());

    public async Task<ReportedConnection> ReadConnectionAsync()
    {
        using var client = CreateClient();
        return await client.GetFromJsonAsync<ReportedConnection>("/api/connection", JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The app returned no connection status.");
    }

    /// <summary>
    /// Asks as the page does, again and again, until the app reports the state or the time to notice has passed.
    /// Returns the last answer, for the caller to assert on.
    /// </summary>
    public async Task<ReportedConnection> WaitForConnectionStateAsync(string state)
    {
        var waited = Stopwatch.StartNew();
        var connection = await ReadConnectionAsync();
        while (connection.State != state && waited.Elapsed < TimeToNotice)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100));
            connection = await ReadConnectionAsync();
        }

        return connection;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await Nats.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("NATS_URL", Nats.Url);
        builder.UseSetting("NATS_CREDS_FILE", credentialsFile);
    }
}

/// <summary>What the app tells the page about its connection to NATS, read from the raw JSON.</summary>
public sealed record ReportedConnection(string State, string? ServerVersion);
