using Npgsql;

namespace Redeliver;

/// <summary>Where the app's own database is and how to sign in to it, from an environment variable.</summary>
public sealed record PostgresSettings(string ConnectionString)
{
    private const string ConnectionStringSetting = "POSTGRES_CONNECTION_STRING";
    private const string Example = "Host=localhost;Database=redeliver;Username=redeliver;Password=...";

    public static PostgresSettings Read(IConfiguration configuration)
    {
        var connectionString = configuration[ConnectionStringSetting];
        Validate(connectionString);

        return new PostgresSettings(connectionString!);
    }

    /// <summary>Creates the source of connections, which first contacts PostgreSQL when it is used.</summary>
    public NpgsqlDataSource CreateDataSource(ILoggerFactory loggerFactory)
    {
        var builder = new NpgsqlDataSourceBuilder(ConnectionString) { Name = "Redeliver" };
        // By default Npgsql tries Kerberos encryption, whose library isn't in the image, and .NET then prints an error.
        // Redeliver doesn't support Kerberos, but if someone requires it, connecting must fail, not go unencrypted.
        if (builder.ConnectionStringBuilder.GssEncryptionMode == GssEncryptionMode.Prefer)
        {
            builder.ConnectionStringBuilder.GssEncryptionMode = GssEncryptionMode.Disable;
        }

        return builder.UseLoggerFactory(loggerFactory).Build();
    }

    private static void Validate(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidSettingException(
                $"{ConnectionStringSetting} is not set. Set it to your PostgreSQL database, such as {Example}.");
        }

        if (!NamesAHost(connectionString))
        {
            // It may hold a password, so the message doesn't repeat it.
            throw new InvalidSettingException(
                $"{ConnectionStringSetting} is not a connection string Redeliver can use. It should look like {Example}.");
        }
    }

    private static bool NamesAHost(string connectionString)
    {
        string? host;
        try
        {
            host = new NpgsqlConnectionStringBuilder(connectionString).Host;
        }
        catch (Exception problem) when (problem is ArgumentException or FormatException)
        {
            host = null;
        }

        return !string.IsNullOrWhiteSpace(host);
    }
}
