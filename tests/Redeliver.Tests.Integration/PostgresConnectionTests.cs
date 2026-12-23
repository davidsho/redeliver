using System.Diagnostics;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class PostgresConnectionTests
{
    private const string ReadPreparations = "SELECT * FROM redeliver_schema ORDER BY version";

    [Fact]
    public async Task The_app_prepares_an_empty_database_without_being_asked_and_a_restart_keeps_it()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using (var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString))
        {
            // Starts the app without sending it a request.
            _ = app.Services;
            await WaitUntilPreparedAsync(postgres);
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
        await using var postgres = await PostgresServer.StartNewAsync();
        await using (var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString))
        {
            (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        }

        await postgres.QueryAsync("INSERT INTO redeliver_schema (version) VALUES (1000)");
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
        (await postgres.QueryAsync("SELECT count(*) FROM pg_tables WHERE schemaname = 'public'")).ShouldBe("0");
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
        // The page asks every 3 seconds and must show the change within 10.
        asked.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task The_log_says_why_PostgreSQL_refused_the_app_but_never_holds_the_password()
    {
        const string wrongPassword = "wrong-but-still-secret";
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionStringWith(wrongPassword));

        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Database.State.ShouldBe("notAvailable");

        app.Log.ShouldContain(entry => entry.Category == "Redeliver.DatabaseCheck" && entry.Exception != null);
        app.Log.ShouldNotContain(entry => $"{entry.Message} {entry.Exception}".Contains(wrongPassword));
    }

    [Fact]
    public async Task The_log_says_why_the_app_may_not_prepare_the_database()
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await postgres.QueryAsync("CREATE ROLE reader LOGIN PASSWORD 'reader'");
        await using var app = await RedeliverApp.StartNewAsync(
            $"{postgres.ConnectionStringWith("reader")};Username=reader;Database=postgres");

        (await app.WaitForDatabaseStateAsync("preparing")).State.ShouldBe("preparing");
        var waited = Stopwatch.StartNew();
        while (!LogsARefusal(app) && waited.Elapsed < TimeSpan.FromSeconds(7))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        LogsARefusal(app).ShouldBeTrue("the log should say that permission was denied");
    }

    private static bool LogsARefusal(RedeliverApp app) =>
        app.Log.Any(entry => entry.Category == "Redeliver.DatabasePreparation"
            && entry.Exception?.Message.Contains("permission denied", StringComparison.Ordinal) == true);

    private static async Task WaitUntilPreparedAsync(PostgresServer postgres)
    {
        const string isPrepared = "SELECT to_regclass('redeliver_schema') IS NOT NULL";
        var waited = Stopwatch.StartNew();
        while (await postgres.QueryAsync(isPrepared) != "t" && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }
    }
}
