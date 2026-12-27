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
    private const int Count = 12000;

    private static int _next = Random.Shared.Next(Count);

    public static int Find()
    {
        int port;
        do
        {
            port = First + (Interlocked.Increment(ref _next) % Count);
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
