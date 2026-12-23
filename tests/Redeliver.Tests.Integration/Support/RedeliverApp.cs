using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Redeliver.Tests.Integration.Support;

/// <summary>The real app, as Program.cs builds it, with a NATS server of its own.</summary>
public sealed class RedeliverApp(
    NatsServer nats, string credentialsFile = "", string postgres = PostgresServer.Unreachable)
    : WebApplicationFactory<Program>
{
    /// <summary>
    /// How soon the API must report a change: the 10 seconds the page has to show it, less the 3 it can wait before
    /// it asks.
    /// </summary>
    private static readonly TimeSpan TimeToReport = TimeSpan.FromSeconds(7);

    public NatsServer Nats { get; } = nats;

    public IReadOnlyList<FakeLogRecord> Log => Services.GetFakeLogCollector().GetSnapshot();

    public static async Task<RedeliverApp> StartNewAsync(string postgres = PostgresServer.Unreachable) =>
        new(await NatsServer.StartNewAsync(), postgres: postgres);

    public async Task<ReportedConnections> ReadConnectionsAsync(CancellationToken cancellationToken = default)
    {
        using var client = CreateClient();
        return await client.GetFromJsonAsync<ReportedConnections>(
                "/api/connection", JsonSerializerOptions.Web, cancellationToken)
            ?? throw new InvalidOperationException("The app returned no connection status.");
    }

    /// <summary>
    /// Asks as the page does, again and again, until the app reports the state or the time to report it has passed.
    /// Returns the last answer, for the caller to assert on.
    /// </summary>
    public Task<ReportedConnection> WaitForConnectionStateAsync(string state) =>
        WaitForStateAsync(state, connections => connections.Nats);

    /// <summary>Does the same for the app's own database.</summary>
    public Task<ReportedConnection> WaitForDatabaseStateAsync(string state) =>
        WaitForStateAsync(state, connections => connections.Database);

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await Nats.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("NATS_URL", Nats.Url);
        builder.UseSetting("NATS_CREDS_FILE", credentialsFile);
        builder.UseSetting("POSTGRES_CONNECTION_STRING", postgres);
        builder.ConfigureLogging(logging => logging.AddFakeLogging());
    }

    private async Task<ReportedConnection> WaitForStateAsync(
        string state, Func<ReportedConnections, ReportedConnection> select)
    {
        using var timeout = new CancellationTokenSource(TimeToReport);
        var connection = select(await ReadConnectionsAsync(timeout.Token));
        try
        {
            while (connection.State != state)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
                connection = select(await ReadConnectionsAsync(timeout.Token));
            }
        }
        catch (OperationCanceledException)
        {
            // Out of time, so the last answer stands.
        }

        return connection;
    }
}

/// <summary>What the app tells the page about its connections, read from the raw JSON.</summary>
public sealed record ReportedConnections(ReportedConnection Nats, ReportedConnection Database);

public sealed record ReportedConnection(string State, string? ServerVersion);
