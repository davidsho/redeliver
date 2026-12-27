using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// Sits between the app and a server on this machine. While it loses data, it leaves connections open but passes
/// nothing on, as a network does when it fails without telling either end. A connection that lost data stays dead.
/// </summary>
public sealed class LossyNetwork : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, port: 0);
    private readonly int _serverPort;

    public LossyNetwork(int serverPort)
    {
        _serverPort = serverPort;
        _listener.Start();
        _ = AcceptAsync();
    }

    public bool LosesData { get; set; }

    /// <summary>Starts to lose data once it has passed on something that contains this text.</summary>
    public string? LosesDataAfter { get; set; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Dispose() => _listener.Dispose();

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                _ = ConnectAsync(await _listener.AcceptTcpClientAsync());
            }
        }
        catch (Exception stopped) when (stopped is SocketException or ObjectDisposedException)
        {
            // Disposed, because the test has finished.
        }
    }

    private async Task ConnectAsync(TcpClient client)
    {
        using var server = new TcpClient();
        using (client)
        {
            await server.ConnectAsync(IPAddress.Loopback, _serverPort);
            var requests = PassOnAsync(client.GetStream(), server.GetStream());
            var answers = PassOnAsync(server.GetStream(), client.GetStream());
            await await Task.WhenAny(requests, answers);
        }
    }

    private async Task PassOnAsync(NetworkStream from, NetworkStream to)
    {
        var buffer = new byte[8192];
        var isDead = false;
        var count = await from.ReadAsync(buffer);
        while (count > 0)
        {
            isDead |= LosesData;
            if (!isDead)
            {
                LosesData |= LosesDataAfter is { } last
                    && Encoding.UTF8.GetString(buffer, 0, count).Contains(last, StringComparison.Ordinal);
                await to.WriteAsync(buffer.AsMemory(0, count));
            }

            count = await from.ReadAsync(buffer);
        }
    }
}
