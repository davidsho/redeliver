using Redeliver.Tests.Integration.Support;

using Shouldly;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Stops and starts PostgreSQL, and reads what the app reports about its database.</summary>
public sealed class DatabaseDriver(RedeliverApp app, PostgresServer postgres)
{
    public Task StopPostgresAsync() => postgres.StopAsync();

    /// <summary>Does nothing if it is already running.</summary>
    public Task StartPostgresAsync() => postgres.StartAsync();

    public async Task RequireConnectedAsync() =>
        (await app.WaitForDatabaseStateAsync("connected")).State
            .ShouldBe("connected", "Precondition failed: Redeliver should be connected to PostgreSQL");

    public async Task AssertConnectedWithServerVersionAsync()
    {
        var expected = new ReportedConnection("connected", await postgres.ReadVersionAsync());
        (await app.WaitForDatabaseStateAsync("connected"))
            .ShouldBe(expected, "Redeliver should report that it is connected, with the server's version");
    }

    public async Task AssertNotAvailableAsync() =>
        (await app.WaitForDatabaseStateAsync("notAvailable")).State
            .ShouldBe("notAvailable", "Redeliver should report that its database is not available");
}
