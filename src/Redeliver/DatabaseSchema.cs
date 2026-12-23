using Npgsql;

namespace Redeliver;

/// <summary>
/// The steps that turn an empty database into the one this version of Redeliver needs. The database's version is
/// how many of them it has had.
/// </summary>
public static class DatabaseSchema
{
    /// <summary>Only ever add to the end. Installed databases have already had the earlier steps.</summary>
    private static readonly string[] Steps =
    [
        """
        CREATE TABLE redeliver_schema (
            version integer PRIMARY KEY,
            prepared_at timestamptz NOT NULL DEFAULT now()
        )
        """
    ];

    public static int LatestVersion => Steps.Length;

    /// <summary>Returns 0 for a database that Redeliver has never prepared.</summary>
    public static async Task<int> ReadVersionAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var find = new NpgsqlCommand("SELECT to_regclass('redeliver_schema') IS NOT NULL", connection);
        var version = 0;
        if (await find.ExecuteScalarAsync(cancellationToken) is true)
        {
            await using var read = new NpgsqlCommand("SELECT max(version) FROM redeliver_schema", connection);
            version = await read.ExecuteScalarAsync(cancellationToken) as int? ?? 0;
        }

        return version;
    }

    /// <summary>Applies the steps the database hasn't had, or none of them if one fails.</summary>
    public static async Task PrepareAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        for (var version = await ReadVersionAsync(connection, cancellationToken); version < LatestVersion; version++)
        {
            // A step can take a while on a large database, so it has no time limit.
            await using var step = new NpgsqlCommand(Steps[version], connection) { CommandTimeout = 0 };
            await step.ExecuteNonQueryAsync(cancellationToken);
            await using var record = new NpgsqlCommand("INSERT INTO redeliver_schema (version) VALUES ($1)", connection);
            record.Parameters.Add(new NpgsqlParameter<int> { TypedValue = version + 1 });
            await record.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
