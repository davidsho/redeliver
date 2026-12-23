using Redeliver.Tests.Integration.Support;

using Reqnroll;

namespace Redeliver.Tests.Integration.Scenarios.Support;

/// <summary>
/// Gives each feature an app and a NATS server of its own, so features can run at the same time. A feature's
/// scenarios share them and run in order.
/// </summary>
[Binding]
public static class Hooks
{
    [BeforeFeature]
    public static async Task StartTheAppAsync(FeatureContext feature) =>
        feature.FeatureContainer.RegisterInstanceAs(await RedeliverApp.StartNewAsync());

    [AfterFeature]
    public static async Task StopTheAppAsync(FeatureContext feature)
    {
        // Nothing to stop if the app never started. Failing here too would hide why.
        if (feature.FeatureContainer.IsRegistered<RedeliverApp>())
        {
            await feature.FeatureContainer.Resolve<RedeliverApp>().DisposeAsync();
        }
    }
}
