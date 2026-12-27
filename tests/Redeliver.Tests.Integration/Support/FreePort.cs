using System.Net;
using System.Net.Sockets;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Finds a port for a setting that can't be 0, which would let the system pick one.</summary>
public static class FreePort
{
    /// <summary>
    /// Below those that Linux and Docker hand out by themselves, because one of those could be taken before the app
    /// uses it.
    /// </summary>
    private const int First = 20000;
    private const int Last = 32000;

    private static int _next = Random.Shared.Next(First, Last);

    public static int Find()
    {
        int port;
        do
        {
            port = Interlocked.Increment(ref _next);
        }
        while (!IsFree(port));

        return port;
    }

    private static bool IsFree(int port)
    {
        using var listener = new TcpListener(IPAddress.Any, port);
        var isFree = true;
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            isFree = false;
        }

        return isFree;
    }
}
