using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>The real app, as Program.cs builds it, with a NATS server of its own.</summary>
public sealed class RedeliverApp(
    NatsServer nats,
    string credentialsFile = "",
    string postgres = PostgresServer.Unreachable,
    string retentionDays = "",
    string auditRetentionDays = "",
    bool isBehindProxy = false,
    CopyVariables? copies = null,
    string allowedSubjects = "",
    string? natsUrl = null,
    int? metricsPort = null,
    NatsFiles? natsFiles = null,
    SingleSignOnVariables? singleSignOn = null,
    Action<IWebHostBuilder>? configure = null)
    : WebApplicationFactory<Program>
{
    /// <summary>
    /// How soon the API must report a change: the 10 seconds the page has to show it, less the 3 it can wait before
    /// it asks.
    /// </summary>
    private static readonly TimeSpan TimeToReport = TimeSpan.FromSeconds(7);

    public const string SetupCodeCategory = "Redeliver.Accounts.SetupCodeIssuer";

    /// <summary>How long the page waits for each answer before it says it can't reach Redeliver.</summary>
    public static readonly TimeSpan TimeToAnswer = TimeSpan.FromSeconds(5);

    /// <summary>How long Redeliver waits for the servers when it starts, before it logs that as a problem.</summary>
    public static readonly TimeSpan TimeForServersToStart = TimeSpan.FromSeconds(30);

    public NatsServer Nats { get; } = nats;

    /// <summary>Moves on only what Redeliver keeps in memory. PostgreSQL has a clock of its own.</summary>
    public MovableClock Clock { get; } = new();

    public IReadOnlyList<FakeLogRecord> Log => Services.GetFakeLogCollector().GetSnapshot();

    /// <summary>
    /// Starts the app on a port of this machine, where a real browser can reach it, and returns its address. Only works
    /// before anything else has started the app, which uses a server in memory otherwise.
    /// </summary>
    public Uri Listen()
    {
        UseKestrel(0);
        StartServer();
        return ClientOptions.BaseAddress;
    }

    public static async Task<RedeliverApp> StartNewAsync(
        string postgres = PostgresServer.Unreachable, bool isBehindProxy = false, string allowedSubjects = "",
        int? metricsPort = null, SingleSignOnVariables? singleSignOn = null, Action<IWebHostBuilder>? configure = null) =>
        new(
            await NatsServer.StartNewAsync(), postgres: postgres, isBehindProxy: isBehindProxy,
            allowedSubjects: allowedSubjects, metricsPort: metricsPort, singleSignOn: singleSignOn, configure: configure);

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

    /// <summary>Waits without sending the app a request, and fails if the entry doesn't appear in time.</summary>
    public async Task WaitForLogAsync(string category, Func<FakeLogRecord, bool> isWanted)
    {
        var waited = Stopwatch.StartNew();
        while (!Log.Any(entry => entry.Category == category && isWanted(entry)))
        {
            if (waited.Elapsed > TimeToReport)
            {
                throw new TimeoutException(
                    $"{category} didn't log the expected entry within {TimeToReport.TotalSeconds} seconds.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Reads the one-time code from the log, as the person setting Redeliver up does.</summary>
    public async Task<string> ReadSetupCodeAsync()
    {
        await WaitForLogAsync(SetupCodeCategory, HoldsCode);
        return Log.Single(HoldsCode).GetStructuredStateValue("Code")
            ?? throw new InvalidOperationException("The log entry holds no code.");

        static bool HoldsCode(FakeLogRecord entry) => entry.GetStructuredStateValue("Code") is not null;
    }

    /// <summary>Stops the app but leaves NATS running, for another app to carry on with.</summary>
    public ValueTask StopAsync() => base.DisposeAsync();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await Nats.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("NATS_URL", natsUrl ?? Nats.Url);
        builder.UseSetting("NATS_CREDS_FILE", credentialsFile);
        builder.UseSetting("NATS_NKEY_FILE", natsFiles?.NKey);
        builder.UseSetting("NATS_CA_FILE", natsFiles?.Authority);
        builder.UseSetting("NATS_CERT_FILE", natsFiles?.Certificate);
        builder.UseSetting("NATS_KEY_FILE", natsFiles?.Key);
        builder.UseSetting("POSTGRES_CONNECTION_STRING", postgres);
        builder.UseSetting("FAILURE_RETENTION_DAYS", retentionDays);
        builder.UseSetting("AUDIT_RETENTION_DAYS", auditRetentionDays);
        builder.UseSetting("COPY_STREAMS", copies?.Streams);
        builder.UseSetting("COPY_RETENTION_HOURS", copies?.RetentionHours);
        builder.UseSetting("COPY_MAX_MB", copies?.MaxMegabytes);
        builder.UseSetting("ALLOWED_SUBJECTS", allowedSubjects);
        builder.UseSetting("METRICS_PORT", metricsPort?.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("OIDC_AUTHORITY", singleSignOn?.Authority);
        builder.UseSetting("OIDC_CLIENT_ID", singleSignOn?.ClientId);
        builder.UseSetting("OIDC_CLIENT_SECRET", singleSignOn?.ClientSecret);
        builder.UseSetting("OIDC_VIEWER", singleSignOn?.Viewer);
        builder.UseSetting("OIDC_OPERATOR", singleSignOn?.Operator);
        builder.UseSetting("OIDC_PUBLISHER", singleSignOn?.Publisher);
        builder.UseSetting("OIDC_ADMIN", singleSignOn?.Admin);
        // What ASPNETCORE_FORWARDEDHEADERS_ENABLED sets.
        builder.UseSetting("FORWARDEDHEADERS_ENABLED", isBehindProxy.ToString());
        builder.ConfigureLogging(logging => logging.AddFakeLogging());
        builder.ConfigureServices(services =>
        {
            // First, because the address has to be known before anything reads or replaces it.
            services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter, CallerAddress>());
            services.AddSingleton<TimeProvider>(Clock);
        });
        configure?.Invoke(builder);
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

/// <summary>The settings that turn on "keep a copy", as an administrator writes them.</summary>
public sealed record CopyVariables(string Streams, string RetentionHours = "", string MaxMegabytes = "");

/// <summary>The settings that turn on single sign-on.</summary>
public sealed record SingleSignOnVariables(
    string Authority, string ClientId, string ClientSecret, string Viewer = "", string Operator = "",
    string Publisher = "", string Admin = "");

/// <summary>The paths of the files, other than a credentials file, that the app signs in to NATS with.</summary>
public sealed record NatsFiles(
    string? NKey = null, string? Authority = null, string? Certificate = null, string? Key = null);

/// <summary>What the app tells the page about its connections, read from the raw JSON.</summary>
public sealed record ReportedConnections(ReportedConnection Nats, ReportedConnection Database);

public sealed record ReportedConnection(string State, string? ServerVersion);
