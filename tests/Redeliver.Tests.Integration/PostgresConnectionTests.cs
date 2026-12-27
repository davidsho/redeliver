using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

using Microsoft.Extensions.Logging;

using Npgsql;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class PostgresConnectionTests
{
    private const string ReadPreparations = """SELECT * FROM "__EFMigrationsHistory" ORDER BY 1""";

    [Fact]
    public async Task The_app_prepares_an_empty_database_without_being_asked_and_a_restart_keeps_it()
    {
        var postgres = await PostgresDatabase.CreateAsync();
        await using (var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString))
        {
            // Reading the log starts the app without sending it a request.
            await WaitUntilPreparedAsync(app);
        }

        var prepared = await postgres.QueryAsync(ReadPreparations);
        await using var restarted = await RedeliverApp.StartNewAsync(postgres.ConnectionString);

        (await restarted.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        prepared.ShouldNotBeEmpty();
        (await postgres.QueryAsync(ReadPreparations)).ShouldBe(prepared);
    }

    [Fact]
    public async Task The_app_starts_without_PostgreSQL_and_prepares_the_database_once_it_is_there()
    {
        await using var postgres = await PostgresServer.CreateStoppedAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Database.State.ShouldBe("notAvailable");

        await postgres.StartAsync();

        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
    }

    [Fact]
    public async Task A_database_prepared_by_a_newer_version_is_reported_and_left_unchanged()
    {
        var postgres = await PostgresDatabase.CreateAsync();
        await using (var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString))
        {
            (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        }

        await postgres.QueryAsync(
            """INSERT INTO "__EFMigrationsHistory" VALUES ('99990101000000_FromANewerVersion', '99.0.0')""");
        var before = await postgres.QueryAsync(ReadPreparations);
        await using var older = await RedeliverApp.StartNewAsync(postgres.ConnectionString);

        (await older.WaitForDatabaseStateAsync("preparedByNewerRedeliver")).State.ShouldBe("preparedByNewerRedeliver");
        (await postgres.QueryAsync(ReadPreparations)).ShouldBe(before);
    }

    [Fact]
    public async Task PostgreSQL_15_is_reported_as_too_old_and_left_unchanged()
    {
        await using var postgres = await PostgresServer.StartNewAsync("15");
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);

        (await app.WaitForDatabaseStateAsync("tooOld"))
            .ShouldBe(new ReportedConnection("tooOld", await postgres.ReadVersionAsync()));
        (await postgres.Database.QueryAsync("SELECT count(*) FROM pg_tables WHERE schemaname = 'public'")).ShouldBe("0");
    }

    [Fact]
    public async Task Without_the_database_a_signed_in_user_still_sees_why_and_carries_on_once_it_returns()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        using var browser = new Browser(app);
        await browser.SetUpAsync(await app.ReadSetupCodeAsync(), AppWithAdmin.Admin, AppWithAdmin.Password);
        (await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

        await postgres.StopAsync();

        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await browser.SendAsync(HttpMethod.Get, "/api/connection")).Status.ShouldBe(HttpStatusCode.OK);
        await postgres.StartAsync();
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        (await browser.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task When_PostgreSQL_stops_answering_the_app_says_so_in_time_for_the_page_to_show_it()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        await postgres.FreezeAsync();

        var asked = Stopwatch.StartNew();
        var connections = await app.ReadConnectionsAsync(TestContext.Current.CancellationToken);

        connections.Database.State.ShouldBe("notAvailable");
        asked.Elapsed.ShouldBeLessThan(RedeliverApp.TimeToAnswer);
    }

    [Fact]
    public async Task Many_pages_asking_while_PostgreSQL_is_frozen_do_not_use_up_its_connections()
    {
        const int pages = 60;
        // Without sharing there is one for each page. With it, there is one for every 5 seconds of the freeze, plus
        // the few in the pool, so this leaves room for a slow machine.
        const int fewConnections = 10;
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        await postgres.FreezeAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, pages)
            .Select(_ => app.ReadConnectionsAsync(TestContext.Current.CancellationToken)));
        await postgres.ThawAsync();

        answers.ShouldAllBe(connections => connections.Database.State == "notAvailable");
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        var connections = await postgres.Database.QueryAsync(
            "SELECT count(*) FROM pg_stat_activity WHERE client_addr IS NOT NULL AND pid <> pg_backend_pid()");
        int.Parse(connections, CultureInfo.InvariantCulture).ShouldBeLessThan(fewConnections);
    }

    [Fact]
    public async Task The_app_recovers_when_the_network_lost_its_connection_without_closing_it()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        var address = new NpgsqlConnectionStringBuilder(postgres.ConnectionString);
        using var network = new LossyNetwork(address.Port);
        address.Port = network.Port;
        await using var app = await RedeliverApp.StartNewAsync(address.ConnectionString);
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");

        network.LosesData = true;
        (await app.WaitForDatabaseStateAsync("notAvailable")).State.ShouldBe("notAvailable");
        network.LosesData = false;

        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
    }

    /// <summary>
    /// A proxy in front of a stopped PostgreSQL does this. Depending on the moment, Npgsql lets the socket's own error
    /// through, which once stopped the whole app.
    /// </summary>
    [Fact]
    public async Task The_app_keeps_running_when_connections_are_dropped_as_they_open()
    {
        using var listener = new TcpListener(IPAddress.Loopback, port: 0);
        listener.Start();
        using var stop = new CancellationTokenSource();
        var dropping = DropConnectionsAsync(listener, stop.Token);
        await using var app = await RedeliverApp.StartNewAsync(
            $"Host=127.0.0.1;Port={((IPEndPoint)listener.LocalEndpoint).Port};Username=redeliver");

        for (var asked = 0; asked < 300; asked++)
        {
            (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Database.State
                .ShouldBe("notAvailable");
            if (dropping.IsCompleted)
            {
                // Only an error can have stopped it already. This throws it.
                await dropping;
            }
        }

        await stop.CancelAsync();
        await dropping;
    }

    [Fact]
    public async Task The_log_says_why_PostgreSQL_refused_the_app_but_never_holds_the_password()
    {
        const string wrongPassword = "wrong-but-still-secret";
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionStringWith(wrongPassword));

        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Database.State.ShouldBe("notAvailable");

        app.Clock.Advance(RedeliverApp.TimeForServersToStart);
        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Database.State.ShouldBe("notAvailable");

        app.Log.ShouldContain(entry => entry.Category == "Redeliver.DatabaseCheck" && entry.Exception != null);
        app.Log.ShouldNotContain(entry => $"{entry.Message} {entry.Exception}".Contains(wrongPassword));
    }

    [Fact]
    public async Task The_log_says_once_that_PostgreSQL_cannot_be_reached()
    {
        await using var app = await RedeliverApp.StartNewAsync(PostgresServer.Unreachable);
        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Database.State.ShouldBe("notAvailable");

        app.Clock.Advance(RedeliverApp.TimeForServersToStart);
        for (var asked = 0; asked < 20; asked++)
        {
            (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Database.State
                .ShouldBe("notAvailable");
        }

        ProblemsWithTheDatabase(app).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Preparing_an_empty_database_logs_no_problems()
    {
        var postgres = await PostgresDatabase.CreateAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);

        await WaitUntilPreparedAsync(app);

        ProblemsWithTheDatabase(app).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_log_says_why_the_app_may_not_prepare_the_database()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await postgres.Database.QueryAsync("CREATE ROLE reader LOGIN PASSWORD 'reader'");
        await using var app = await RedeliverApp.StartNewAsync(
            $"{postgres.ConnectionStringWith("reader")};Username=reader;Database=postgres");

        (await app.WaitForDatabaseStateAsync("preparing")).State.ShouldBe("preparing");
        await app.WaitForLogAsync("Redeliver.DatabasePreparation", entry =>
            entry.Exception?.Message.Contains("permission denied", StringComparison.Ordinal) == true);
    }

    private static async Task DropConnectionsAsync(TcpListener listener, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                using var connection = await listener.AcceptSocketAsync(stop);
                connection.LingerState = new LingerOption(enable: true, seconds: 0);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The test has finished with the listener.
        }
    }

    private static IEnumerable<string> ProblemsWithTheDatabase(RedeliverApp app) =>
        app.Log.Where(entry => entry.Level >= LogLevel.Warning && entry.Category != "Redeliver.ConnectionCheck"
                && entry.Category?.StartsWith("NATS", StringComparison.Ordinal) != true)
            .Select(entry => $"{entry.Category}: {entry.Message}");

    private static Task WaitUntilPreparedAsync(RedeliverApp app) =>
        app.WaitForLogAsync("Redeliver.DatabasePreparation", entry => entry.Message == "The database is ready");
}
