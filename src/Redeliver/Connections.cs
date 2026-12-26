namespace Redeliver;

/// <summary>The state of the servers Redeliver needs, each reported whatever the other's state.</summary>
public sealed record Connections(ConnectionStatus Nats, DatabaseStatus Database)
{
    /// <summary>Asks both at the same time, so that a slow one doesn't delay the answer about the other.</summary>
    public static async Task<Connections> ReadAsync(
        ConnectionCheck natsCheck, DatabaseCheck databaseCheck, CancellationToken cancellationToken)
    {
        var nats = natsCheck.RunAsync(cancellationToken);
        var database = databaseCheck.RunAsync(cancellationToken);
        await Task.WhenAll(nats, database);
        return new Connections(await nats, await database);
    }
}
