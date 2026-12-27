using NATS.Client.Core;

namespace Redeliver;

/// <summary>
/// The servers to connect to, separated by commas, and the username and password or the token that the setting held.
/// They are apart because the NATS client logs the address, and would show the username.
/// </summary>
public sealed record NatsAddress(string Url, NatsAuthOpts SignIn)
{
    private static readonly string[] Schemes = ["nats", "tls", "ws", "wss"];

    /// <exception cref="UriFormatException">It isn't an address of NATS, or holds a character that must be encoded.</exception>
    public static NatsAddress Parse(string setting)
    {
        // As the client splits them. It signs in to all of them with what the first one holds.
        var servers = setting.Split(',');
        ValidateFirstHoldsSignIn(servers);
        var url = string.Join(',', servers.Select(RemoveSignIn));
        ValidateHoldsNoSignIn(url);

        return new NatsAddress(url, ReadSignIn(ParseServer(servers[0])));
    }

    /// <summary>
    /// Otherwise the sign-in would be ignored. A comma in a password looks the same, and what comes before it would be
    /// logged.
    /// </summary>
    private static void ValidateFirstHoldsSignIn(string[] servers)
    {
        if (!HoldsSignIn(servers[0]) && servers.Any(HoldsSignIn))
        {
            throw new UriFormatException("Only a server after the first holds a username, password or token.");
        }
    }

    private static bool HoldsSignIn(string server) => ParseServer(server).UserInfo.Length > 0;

    /// <summary>
    /// A password with a character such as / ends the address early, and the rest would be taken for a path and logged.
    /// </summary>
    private static void ValidateHoldsNoSignIn(string url)
    {
        if (url.Contains('@'))
        {
            throw new UriFormatException("The address holds an @ after the server's name.");
        }
    }

    private static string RemoveSignIn(string server) =>
        HoldsSignIn(server)
            ? new UriBuilder(ParseServer(server)) { UserName = "", Password = "" }.Uri.AbsoluteUri
            : server;

    private static NatsAuthOpts ReadSignIn(Uri server)
    {
        var parts = new UriBuilder(server);
        var name = Uri.UnescapeDataString(parts.UserName);
        var password = Uri.UnescapeDataString(parts.Password);

        return password.Length == 0
            ? NatsAuthOpts.Default with { Token = name }
            : NatsAuthOpts.Default with { Username = name, Password = password };
    }

    private static Uri ParseServer(string server)
    {
        // The scheme can be left out, as the client allows.
        var uri = new Uri(server.Contains("://", StringComparison.Ordinal) ? server : $"nats://{server}");
        if (!Schemes.Contains(uri.Scheme))
        {
            throw new UriFormatException($"NATS can't be reached by {uri.Scheme}.");
        }

        return uri;
    }
}
