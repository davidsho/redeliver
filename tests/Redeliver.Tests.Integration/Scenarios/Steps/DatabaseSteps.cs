using Redeliver.Tests.Integration.Scenarios.Drivers;

using Reqnroll;

namespace Redeliver.Tests.Integration.Scenarios.Steps;

[Binding]
public sealed class DatabaseSteps(DatabaseDriver database)
{
    [Given("Redeliver is connected to PostgreSQL")]
    public async Task GivenRedeliverIsConnectedToPostgresAsync()
    {
        await database.StartPostgresAsync();
        await database.RequireConnectedAsync();
    }

    [When("PostgreSQL stops")]
    public Task WhenPostgresStopsAsync() => database.StopPostgresAsync();

    [When("PostgreSQL starts again")]
    public Task WhenPostgresStartsAgainAsync() => database.StartPostgresAsync();

    [Then("Redeliver reports that it is connected to PostgreSQL, with the server's version")]
    public Task ThenRedeliverReportsThatItIsConnectedToPostgresWithTheServersVersionAsync() =>
        database.AssertConnectedWithServerVersionAsync();

    [Then("Redeliver reports that its database is not available")]
    public Task ThenRedeliverReportsThatItsDatabaseIsNotAvailableAsync() => database.AssertNotAvailableAsync();
}
