using NATS.Client.Core;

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

    public NatsOpts ToOptions(ILoggerFactory loggerFactory) => NatsOpts.Default with
    {
        Name = "Redeliver",
        Url = Url,
        AuthOpts = NatsAuthOpts.Default with { CredsFile = CredentialsFile },
        LoggerFactory = loggerFactory
    };

    private static void Validate(string? url, string? credentialsFile)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidSettingException(
                $"{UrlSetting} is not set. Set it to the address of your NATS server, such as nats://localhost:4222.");
        }

        if (!string.IsNullOrWhiteSpace(credentialsFile) && !File.Exists(credentialsFile))
        {
            throw new InvalidSettingException(
                $"{CredentialsFileSetting} is set to '{credentialsFile}', but there is no file there that Redeliver can read.");
        }
    }
}
