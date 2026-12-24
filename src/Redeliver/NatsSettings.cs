using NATS.Client.Core;

using Redeliver.Failures;

namespace Redeliver;

/// <summary>Where NATS is and how to sign in to it, from environment variables.</summary>
public sealed record NatsSettings(string Url, string? CredentialsFile)
{
    private const string UrlSetting = "NATS_URL";
    private const string CredentialsFileSetting = "NATS_CREDS_FILE";

    public static NatsSettings Read(IConfiguration configuration)
    {
        var url = configuration[UrlSetting];
        var credentialsFile = configuration[CredentialsFileSetting];
        Validate(url, credentialsFile);

        return new NatsSettings(url!, string.IsNullOrWhiteSpace(credentialsFile) ? null : credentialsFile);
    }

    /// <summary>Creates the connection, which first contacts NATS when it is used.</summary>
    public NatsConnection CreateConnection(ILoggerFactory loggerFactory)
    {
        try
        {
            return new NatsConnection(NatsOpts.Default with
            {
                Name = "Redeliver",
                Url = Url,
                AuthOpts = NatsAuthOpts.Default with { CredsFile = CredentialsFile },
                // Otherwise the client gives up for good when NATS refuses it twice, even if NATS would accept it later.
                IgnoreAuthErrorAbort = true,
                // The default would replace every character outside ASCII with a question mark.
                HeaderEncoding = ReplayHeaders.Encoding,
                LoggerFactory = loggerFactory
            });
        }
        catch (Exception problem) when (problem is UriFormatException or ArgumentException)
        {
            // The address may hold a password, so the message doesn't repeat it.
            throw new InvalidSettingException(
                $"{UrlSetting} is not an address Redeliver can use. It should look like nats://localhost:4222.");
        }
    }

    private static void Validate(string? url, string? credentialsFile)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidSettingException(
                $"{UrlSetting} is not set. Set it to the address of your NATS server, such as nats://localhost:4222.");
        }

        if (!string.IsNullOrWhiteSpace(credentialsFile))
        {
            ValidateCanRead(credentialsFile);
        }
    }

    private static void ValidateCanRead(string credentialsFile)
    {
        try
        {
            File.OpenRead(credentialsFile).Dispose();
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            throw new InvalidSettingException(
                $"{CredentialsFileSetting} is set to a file Redeliver can't read. {problem.Message}");
        }
    }
}
