using Redeliver.Tests.Integration.Scenarios.Drivers;

using Reqnroll;

namespace Redeliver.Tests.Integration.Scenarios.Steps;

[Binding]
public sealed class ConnectionSteps(ConnectionDriver connection)
{
    [Given("Redeliver is connected to NATS")]
    public async Task GivenRedeliverIsConnectedToNatsAsync()
    {
        await connection.RestoreNatsAsync();
        await connection.RequireConnectedAsync();
    }

    [When("NATS stops")]
    public Task WhenNatsStopsAsync() => connection.StopNatsAsync();

    [When("NATS starts again")]
    public Task WhenNatsStartsAgainAsync() => connection.StartNatsAsync();

    [When("NATS restarts without JetStream")]
    public Task WhenNatsRestartsWithoutJetStreamAsync() => connection.RestartNatsWithoutJetStreamAsync();

    [Then("Redeliver reports that it is connected to NATS, with the server's version")]
    public Task ThenRedeliverReportsThatItIsConnectedToNatsWithTheServersVersionAsync() =>
        connection.AssertConnectedWithServerVersionAsync();

    [Then("Redeliver reports that it is not connected to NATS")]
    public Task ThenRedeliverReportsThatItIsNotConnectedToNatsAsync() => connection.AssertNotConnectedAsync();

    [Then("Redeliver reports that JetStream is not available")]
    public Task ThenRedeliverReportsThatJetStreamIsNotAvailableAsync() =>
        connection.AssertJetStreamNotAvailableAsync();
}
