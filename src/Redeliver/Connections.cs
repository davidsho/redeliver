namespace Redeliver;

/// <summary>What the page shows about the servers Redeliver needs, each reported whatever the other's state.</summary>
public sealed record Connections(ConnectionStatus Nats, DatabaseStatus Database);
