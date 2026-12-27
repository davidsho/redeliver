using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using NATS.Client.Core;
using NATS.NKeys;

using Redeliver.Failures;

namespace Redeliver;

/// <summary>Where NATS is and how to sign in to it, from environment variables.</summary>
public sealed record NatsSettings(
    string Url,
    string? CredentialsFile,
    string? NKeyFile,
    string? AuthorityFile,
    string? CertificateFile,
    string? KeyFile)
{
    private const string UrlSetting = "NATS_URL";
    private const string CredentialsFileSetting = "NATS_CREDS_FILE";
    private const string NKeyFileSetting = "NATS_NKEY_FILE";
    private const string AuthorityFileSetting = "NATS_CA_FILE";
    private const string CertificateFileSetting = "NATS_CERT_FILE";
    private const string KeyFileSetting = "NATS_KEY_FILE";

    /// <summary>How the seed of a user's NKey starts.</summary>
    private const string UserSeedPrefix = "SU";

    public static NatsSettings Read(IConfiguration configuration)
    {
        var settings = new NatsSettings(
            configuration[UrlSetting] ?? "",
            ReadPath(configuration, CredentialsFileSetting),
            ReadPath(configuration, NKeyFileSetting),
            ReadPath(configuration, AuthorityFileSetting),
            ReadPath(configuration, CertificateFileSetting),
            ReadPath(configuration, KeyFileSetting));
        settings.Validate();

        return settings;
    }

    /// <summary>Creates the connection, which first contacts NATS when it is used.</summary>
    public NatsConnection CreateConnection(NatsClientLog log)
    {
        var nkey = NKeyFile is null ? NatsAuthOpts.Default : ReadNKey(NKeyFile);
        try
        {
            var address = NatsAddress.Parse(Url);
            return new NatsConnection(NatsOpts.Default with
            {
                Name = "Redeliver",
                Url = address.Url,
                AuthOpts = address.SignIn with
                {
                    CredsFile = CredentialsFile,
                    NKey = nkey.NKey,
                    Seed = nkey.Seed
                },
                TlsOpts = NatsTlsOpts.Default with
                {
                    CaFile = AuthorityFile,
                    CertFile = CertificateFile,
                    KeyFile = KeyFile
                },
                // Otherwise the client gives up for good when NATS refuses it twice, even if NATS would accept it later.
                IgnoreAuthErrorAbort = true,
                // The default would replace every character outside ASCII with a question mark.
                HeaderEncoding = SentHeaders.Encoding,
                LoggerFactory = log
            });
        }
        catch (Exception problem) when (problem is UriFormatException or ArgumentException)
        {
            // The address may hold a password, so the message doesn't repeat it.
            throw new InvalidSettingException(
                $"{UrlSetting} is not an address Redeliver can use. It should look like nats://localhost:4222. "
                + "In a username, password or token, write special characters percent-encoded, such as %40 for @.");
        }
    }

    private static string? ReadPath(IConfiguration configuration, string setting) =>
        configuration[setting] is { } path && !string.IsNullOrWhiteSpace(path) ? path : null;

    /// <summary>Not with the client's own NKeyFile, which refuses a file that holds only a seed.</summary>
    private static NatsAuthOpts ReadNKey(string file)
    {
        ValidateCanRead(NKeyFileSetting, file);
        try
        {
            var seed = File.ReadLines(file).Select(line => line.Trim())
                .FirstOrDefault(line => line.StartsWith(UserSeedPrefix, StringComparison.Ordinal));
            using var key = KeyPair.FromSeed(seed);
            return NatsAuthOpts.Default with { NKey = key.GetPublicKey(), Seed = seed };
        }
        // An IndexOutOfRangeException if there is no seed, or only the start of one.
        catch (Exception problem) when (
            problem is NKeysException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            // Without saying what it holds, because that may be a seed with a mistake in it.
            throw new InvalidSettingException(
                $"{NKeyFileSetting} is set to a file without a valid user seed, which is a line that starts with "
                + $"{UserSeedPrefix}.");
        }
    }

    private void Validate()
    {
        if (string.IsNullOrWhiteSpace(Url))
        {
            throw new InvalidSettingException(
                $"{UrlSetting} is not set. Set it to the address of your NATS server, such as nats://localhost:4222.");
        }

        if (CredentialsFile is not null && NKeyFile is not null)
        {
            throw new InvalidSettingException(
                $"{CredentialsFileSetting} and {NKeyFileSetting} are both set. Set only the one your NATS server uses.");
        }

        ValidateHasPartner(CertificateFileSetting, CertificateFile, KeyFileSetting, KeyFile);
        ValidateHasPartner(KeyFileSetting, KeyFile, CertificateFileSetting, CertificateFile);
        ValidateCanRead(CredentialsFileSetting, CredentialsFile);
        ValidateCanRead(AuthorityFileSetting, AuthorityFile);
        ValidateCanRead(CertificateFileSetting, CertificateFile);
        ValidateCanRead(KeyFileSetting, KeyFile);
        ValidateAuthority();
        ValidateCertificate();
    }

    private static void ValidateHasPartner(string setting, string? file, string partnerSetting, string? partner)
    {
        if (file is not null && partner is null)
        {
            throw new InvalidSettingException(
                $"{setting} is set but {partnerSetting} is not set. A client certificate needs both.");
        }
    }

    private static void ValidateCanRead(string setting, string? file)
    {
        try
        {
            if (file is not null)
            {
                File.OpenRead(file).Dispose();
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            throw new InvalidSettingException($"{setting} is set to a file Redeliver can't read. {problem.Message}");
        }
    }

    private void ValidateAuthority()
    {
        if (AuthorityFile is not null && !HoldsCertificate(AuthorityFile))
        {
            throw new InvalidSettingException(
                $"{AuthorityFileSetting} is set to a file without a valid certificate in PEM format.");
        }
    }

    private static bool HoldsCertificate(string file)
    {
        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFromPemFile(file);
        }
        catch (CryptographicException)
        {
            // Then it stays empty.
        }

        return certificates.Count > 0;
    }

    private void ValidateCertificate()
    {
        try
        {
            if (CertificateFile is not null)
            {
                X509Certificate2.CreateFromPemFile(CertificateFile, KeyFile).Dispose();
            }
        }
        // An ArgumentException if both are valid but don't belong together.
        catch (Exception problem) when (problem is CryptographicException or ArgumentException)
        {
            throw new InvalidSettingException(
                $"{CertificateFileSetting} and {KeyFileSetting} are not a certificate and its own key, both in PEM "
                + "format. The key can't have a password.");
        }
    }
}
