using Redeliver.Tests.Integration.Support;

using Shouldly;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Stops and starts NATS, and reads what the app reports about its connection.</summary>
public sealed class ConnectionDriver(RedeliverApp app)
{
    public Task StopNatsAsync() => app.Nats.StopAsync();

    public Task StartNatsAsync() => app.Nats.StartAsync(NatsServer.WithJetStream);

    public async Task RestartNatsWithoutJetStreamAsync()
    {
        await app.Nats.StopAsync();
        await app.Nats.StartAsync(NatsServer.WithoutJetStream);
    }

    /// <summary>Starts NATS with JetStream if an earlier scenario left it stopped or without.</summary>
    public async Task RestoreNatsAsync()
    {
        await app.Nats.StopAsync();
        await app.Nats.StartAsync(NatsServer.WithJetStream);
    }

    public async Task RequireConnectedAsync() =>
        (await app.WaitForConnectionStateAsync("connected")).State
            .ShouldBe("connected", "Precondition failed: Redeliver should be connected to NATS");

    public async Task AssertConnectedWithServerVersionAsync()
    {
        var expected = new ReportedConnection("connected", await app.Nats.ReadVersionAsync());
        (await app.WaitForConnectionStateAsync("connected"))
            .ShouldBe(expected, "Redeliver should report that it is connected, with the server's version");
    }

    public async Task AssertNotConnectedAsync() =>
        (await app.WaitForConnectionStateAsync("notConnected")).State
            .ShouldBe("notConnected", "Redeliver should report that it is not connected to NATS");

    public async Task AssertJetStreamNotAvailableAsync() =>
        (await app.WaitForConnectionStateAsync("jetStreamNotAvailable")).State
            .ShouldBe("jetStreamNotAvailable", "Redeliver should report that JetStream is not available");
}
