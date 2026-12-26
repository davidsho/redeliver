using System.Net;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// Starts and stops the app while its servers carry on. Each test has a NATS server and a database of its own, and the
/// tests are split over several classes because only different classes run at the same time.
/// </summary>
public abstract class FailureCaptureTest : IAsyncLifetime
{
    private const string Terminations = "$JS.EVENT.ADVISORY.CONSUMER.MSG_TERMINATED.>";
    protected const string OwnStream = "REDELIVER_FAILURES";

    protected NatsServer Nats { get; private set; } = null!;

    protected PostgresDatabase Postgres { get; private set; } = null!;

    /// <summary>Only for a class that stops PostgreSQL.</summary>
    protected PostgresServer? OwnPostgresServer { get; private set; }

    protected virtual bool StopsPostgres => false;

    protected Services Services { get; set; } = null!;

    protected Browser? Browser { get; private set; }

    protected FailureList List => new(Browser!);

    protected RedeliverApp? App { get; private set; }

    protected static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Nats = await NatsServer.StartNewAsync();
        OwnPostgresServer = StopsPostgres ? await PostgresServer.StartNewAsync() : null;
        Postgres = OwnPostgresServer?.Database ?? await PostgresDatabase.CreateAsync();
        Services = new Services(Nats);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAppAsync();
        await Services.DisposeAsync();
        await Nats.DisposeAsync();
        if (OwnPostgresServer is not null)
        {
            await OwnPostgresServer.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    protected async Task StartAppAsync(
        string retentionDays = "", string captureState = "running", string auditRetentionDays = "",
        CopyVariables? copies = null)
    {
        App = new RedeliverApp(
            Nats, postgres: Postgres.ConnectionString, retentionDays: retentionDays,
            auditRetentionDays: auditRetentionDays, copies: copies);
        Browser = new Browser(App);
        (await App.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        if ((await Browser.ReadSetupAsync()).Read("needed") == "True")
        {
            await Browser.SetUpAsync(await App.ReadSetupCodeAsync(), AppWithAdmin.Admin, AppWithAdmin.Password);
        }

        (await Browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        (await List.WaitForCaptureStateAsync(captureState)).Capture.State.ShouldBe(captureState);
    }

    protected async Task StopAppAsync()
    {
        Browser?.Dispose();
        if (App is not null)
        {
            await App.StopAsync();
        }
    }

    protected async Task RestartAppAsync(string retentionDays = "", string auditRetentionDays = "")
    {
        await StopAppAsync();
        await StartAppAsync(retentionDays, auditRetentionDays: auditRetentionDays);
    }

    /// <summary>Creates the stream again if there is one.</summary>
    protected async Task CreateOrdersAsync()
    {
        await Services.CreateStreamAsync("ORDERS");
        await Services.AddConsumerAsync("ORDERS", "billing");
    }

    protected async Task TerminateAsync(int count)
    {
        for (var message = 0; message < count; message++)
        {
            await Services.PublishAsync("ORDERS.created", [1]);
            await Services.TerminateNextAsync("ORDERS", "billing");
        }
    }

    protected async Task WaitUntilRecordingAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        var streams = new List<string>();
        while (streams.Count == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
            await foreach (var name in Services.JetStream.ListStreamNamesAsync(Terminations, timeout.Token))
            {
                streams.Add(name);
            }
        }
    }

    protected async Task AssertListsSequencesAsync(params long[] sequences) =>
        (await List.WaitForAsync(
            answer => answer.Failures.Count == sequences.Length, FailureList.TimeToRecover))
        .Failures.Select(failure => failure.Sequence).Order().ShouldBe(sequences);

    protected async Task MakeOlderAsync(long sequence, string age) =>
        await Postgres.QueryAsync(
            $"""UPDATE "Failures" SET "AnnouncedAt" = now() - interval '{age}' WHERE "Sequence" = {sequence}""");

    protected async Task AssertStoredCountBecomesAsync(string expected)
    {
        using var timeout = new CancellationTokenSource(FailureList.TimeToRecover);
        var count = await ReadStoredCountAsync();
        while (count != expected && !timeout.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
            count = await ReadStoredCountAsync();
        }

        count.ShouldBe(expected);
    }

    private Task<string> ReadStoredCountAsync() => Postgres.QueryAsync("""SELECT count(*) FROM "Failures" """);
}
