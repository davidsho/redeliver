using Redeliver.Tests.Integration.Scenarios.Drivers;
using Redeliver.Tests.Integration.Support;

using Reqnroll;

namespace Redeliver.Tests.Integration.Scenarios.Support;

/// <summary>
/// Gives each feature an app, a NATS server and a PostgreSQL server of its own, so features can run at the same time.
/// A feature's scenarios share them and run in order.
/// </summary>
[Binding]
public static class Hooks
{
    /// <summary>What an administrator has set for every feature.</summary>
    private const string AllowedSubjects = "ORDERS.>,NOTICES.>";

    [BeforeFeature]
    public static async Task StartTheAppAsync(FeatureContext feature)
    {
        var postgres = await PostgresServer.StartNewAsync();
        feature.FeatureContainer.RegisterInstanceAs(postgres);
        feature.FeatureContainer.RegisterInstanceAs(postgres.Database);
        feature.FeatureContainer.RegisterInstanceAs(await RedeliverApp.StartNewAsync(
            postgres.ConnectionString, allowedSubjects: AllowedSubjects));
    }

    /// <summary>Reqnroll disposes only what it can without waiting, which leaves this one out.</summary>
    [AfterScenario]
    public static async Task StopTheServicesAsync(ServiceDriver services) => await services.DisposeAsync();

    [AfterFeature]
    public static async Task StopTheAppAsync(FeatureContext feature)
    {
        // Nothing to stop if the app never started. Failing here too would hide why.
        if (feature.FeatureContainer.IsRegistered<RedeliverApp>())
        {
            await feature.FeatureContainer.Resolve<RedeliverApp>().DisposeAsync();
        }

        if (feature.FeatureContainer.IsRegistered<PostgresServer>())
        {
            await feature.FeatureContainer.Resolve<PostgresServer>().DisposeAsync();
        }
    }
}
