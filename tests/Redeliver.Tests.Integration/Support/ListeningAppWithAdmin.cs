namespace Redeliver.Tests.Integration.Support;

/// <summary>An app with an Admin that a real browser can reach.</summary>
public sealed class ListeningAppWithAdmin : AppWithAdmin
{
    public Uri Address { get; private set; } = null!;

    protected override void Prepare(RedeliverApp app) => Address = app.Listen();
}
