using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// A real PostgreSQL server in a container of its own, on a port Docker picks. Set POSTGRES_VERSION to choose the
/// version.
/// </summary>
/// <remarks>Stopping it stops the process inside the container, for the reason given in <see cref="NatsServer"/>.</remarks>
public sealed class PostgresServer : IAsyncDisposable
{
    public const string Password = "not-to-be-logged";

    /// <summary>Nothing listens here, for tests that aren't about the database.</summary>
    public const string Unreachable = "Host=127.0.0.1;Port=1";

    private const int Port = 5432;
    private const string WantedPath = "/tmp/postgres-wanted";

    /// <summary>
    /// Runs PostgreSQL for as long as the file exists. Many apps share one server, so it takes more connections than
    /// usual. It needn't survive a power cut, so it doesn't wait for the disk.
    /// </summary>
    private const string RunWhileWanted =
        $"while true; do [ -f {WantedPath} ] && docker-entrypoint.sh postgres -c max_connections=1000 -c fsync=off; "
        + "sleep 0.1; done";

    private readonly IContainer _container;

    private PostgresServer(string version) =>
        _container = new ContainerBuilder($"postgres:{version}-alpine")
            .WithEnvironment("POSTGRES_PASSWORD", Password)
            .WithEntrypoint("sh", "-c", RunWhileWanted)
            .WithPortBinding(Port, assignRandomHostPort: true)
            .Build();

    public string ConnectionString => ConnectionStringWith(Password);

    /// <summary>The one it starts with, which an app uses unless it is told otherwise.</summary>
    public PostgresDatabase Database => new(this, "postgres");

    private static string Version =>
        Environment.GetEnvironmentVariable("POSTGRES_VERSION") is { Length: > 0 } version ? version : "19";

    public static Task<PostgresServer> StartNewAsync() => StartNewAsync(Version);

    public static async Task<PostgresServer> StartNewAsync(string version)
    {
        var server = await CreateStoppedAsync(version);
        await server.StartAsync();
        return server;
    }

    /// <summary>Its address is known, but PostgreSQL isn't running yet.</summary>
    public static Task<PostgresServer> CreateStoppedAsync() => CreateStoppedAsync(Version);

    public string ConnectionStringWith(string password) =>
        $"Host={_container.Hostname};Port={_container.GetMappedPublicPort(Port)};Username=postgres;Password={password}";

    /// <summary>Waits for it to answer over TCP, which it doesn't do while it sets itself up the first time.</summary>
    public Task StartAsync() =>
        RunAsync($"touch {WantedPath}; until pg_isready -q -h 127.0.0.1; do sleep 0.1; done");

    public Task StopAsync() =>
        RunAsync($"rm -f {WantedPath}; pkill -INT -o postgres; while pgrep postgres; do sleep 0.1; done");

    /// <summary>Leaves the processes and their connections in place, but PostgreSQL no longer answers.</summary>
    public Task FreezeAsync() => RunAsync("pkill -STOP postgres");

    public Task ThawAsync() => RunAsync("pkill -CONT postgres");

    public async Task<string> ReadVersionAsync() =>
        (await RunAsync("postgres --version")).Trim().Replace("postgres (PostgreSQL) ", "", StringComparison.Ordinal);

    /// <summary>Everything stored in one of its databases, as text.</summary>
    public Task<string> DumpAsync(string database) =>
        RunAsync("pg_dump", "-U", "postgres", "--data-only", "--inserts", database);

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static async Task<PostgresServer> CreateStoppedAsync(string version)
    {
        var server = new PostgresServer(version);
        await server._container.StartAsync();
        return server;
    }

    private Task<string> RunAsync(string shellCommand) => RunAsync("sh", "-c", shellCommand);

    private async Task<string> RunAsync(params string[] command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await _container.ExecAsync(command, timeout.Token);
        return result.ExitCode == 0
            ? result.Stdout
            : throw new InvalidOperationException($"'{string.Join(' ', command)}' failed in the PostgreSQL container: {result.Stderr}");
    }
}
