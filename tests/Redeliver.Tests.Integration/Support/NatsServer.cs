using System.Text;

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// A real NATS server in a container of its own, on a port Docker picks. Set NATS_VERSION to choose the version.
/// </summary>
/// <remarks>
/// Docker gives a restarted container a different port, so stopping NATS stops the process inside the container
/// and leaves the container, and so the address, alone.
/// </remarks>
public sealed class NatsServer : IAsyncDisposable
{
    public const string WithJetStream = "--jetstream";
    public const string WithoutJetStream = "";

    private const int Port = 4222;
    private const string ConfigPath = "/tmp/nats.conf";
    private const string WithConfig = $"--config {ConfigPath}";
    private const string ArgumentsPath = "/tmp/nats-arguments";

    /// <summary>Runs NATS for as long as the arguments file exists.</summary>
    private const string RunWhileWanted =
        $"while true; do [ -f {ArgumentsPath} ] && nats-server $(cat {ArgumentsPath}); sleep 0.1; done";

    private readonly IContainer _container;

    private NatsServer(string config, (string Path, string Text)[] files) =>
        _container = files.Append((Path: ConfigPath, Text: config))
            .Aggregate(
                new ContainerBuilder($"nats:{Version}-alpine"),
                (builder, file) =>
                    builder.WithResourceMapping(Encoding.UTF8.GetBytes(file.Text), FilePath.Of(file.Path)))
            .WithEntrypoint("sh", "-c", RunWhileWanted)
            .WithPortBinding(Port, assignRandomHostPort: true)
            .Build();

    public string Url => $"nats://{_container.Hostname}:{_container.GetMappedPublicPort(Port)}";

    private static string Version =>
        Environment.GetEnvironmentVariable("NATS_VERSION") is { Length: > 0 } version ? version : "2.15";

    public static Task<NatsServer> StartNewAsync() => StartNewAsync(WithJetStream, config: "");

    public static Task<NatsServer> StartNewWithConfigAsync(string config, params (string Path, string Text)[] files) =>
        StartNewAsync(WithConfig, config, files);

    /// <summary>
    /// Moves the arguments into place, because a file that is written there is empty at first, and NATS could start
    /// without them.
    /// </summary>
    public Task StartAsync(string arguments) =>
        RunAsync(
            $"echo '{arguments}' > {ArgumentsPath}.new && mv {ArgumentsPath}.new {ArgumentsPath} "
            + $"&& until nc -z 127.0.0.1 {Port}; do sleep 0.1; done");

    public async Task RestartAsync(string arguments)
    {
        await StopAsync();
        await StartAsync(arguments);
    }

    public async Task RestartWithConfigAsync(string config)
    {
        await StopAsync();
        await _container.CopyAsync(Encoding.UTF8.GetBytes(config), ConfigPath);
        await StartAsync(WithConfig);
    }

    public Task StopAsync() =>
        RunAsync($"rm {ArgumentsPath}; pkill nats-server; while pgrep nats-server; do sleep 0.1; done");

    /// <summary>Gives NATS no chance to finish what it is doing.</summary>
    public async Task KillAndRestartAsync(string arguments)
    {
        await RunAsync($"rm {ArgumentsPath}; pkill -KILL nats-server; while pgrep nats-server; do sleep 0.1; done");
        await StartAsync(arguments);
    }

    /// <summary>Leaves the process and its connections in place, but NATS no longer answers.</summary>
    public Task FreezeAsync() => RunAsync("pkill -STOP nats-server");

    public async Task<string> ReadVersionAsync() =>
        (await RunAsync("nats-server --version")).Trim().Replace("nats-server: v", "", StringComparison.Ordinal);

    /// <summary>How many times this server has refused a client's credentials.</summary>
    public async Task<int> CountRefusalsAsync()
    {
        var (stdout, stderr) = await _container.GetLogsAsync();
        return (stdout + stderr).Split("authentication error").Length - 1;
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static async Task<NatsServer> StartNewAsync(
        string arguments, string config, params (string Path, string Text)[] files)
    {
        var server = new NatsServer(config, files);
        await server._container.StartAsync();
        await server.StartAsync(arguments);
        return server;
    }

    private async Task<string> RunAsync(string command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await _container.ExecAsync(["sh", "-c", command], timeout.Token);
        return result.ExitCode == 0
            ? result.Stdout
            : throw new InvalidOperationException($"'{command}' failed in the NATS container: {result.Stderr}");
    }
}
