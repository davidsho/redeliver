using Npgsql;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// An empty database of its own for a test, a class or a feature, on a real PostgreSQL server that they share, because
/// starting a server takes far longer than creating a database. A test that stops the server or changes more than its
/// own database needs a <see cref="PostgresServer"/> of its own.
/// </summary>
/// <remarks>Testcontainers removes the shared server, and so every database, when the test run ends.</remarks>
public sealed class PostgresDatabase(PostgresServer server, string name)
{
    private static readonly Lazy<Task<PostgresServer>> SharedServer = new(PostgresServer.StartNewAsync);

    private static int _created;

    public string ConnectionString => $"{server.ConnectionString};Database={name}";

    public static async Task<PostgresDatabase> CreateAsync()
    {
        var shared = await SharedServer.Value;
        var name = $"test_{Interlocked.Increment(ref _created)}";
        await shared.Database.QueryAsync($"CREATE DATABASE {name}");
        return new PostgresDatabase(shared, name);
    }

    /// <summary>
    /// Runs SQL as a superuser and returns the rows as plain text, one on each line, with "|" between the columns.
    /// </summary>
    /// <remarks>Each call has a connection of its own, because a pooled one breaks when PostgreSQL stops.</remarks>
    public async Task<string> QueryAsync(string sql)
    {
        await using var connection = new NpgsqlConnection($"{ConnectionString};Pooling=false");
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { AllResultTypesAreUnknown = true };
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        do
        {
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount)
                    .Select(column => reader.IsDBNull(column) ? "" : reader.GetString(column))));
            }
        }
        while (await reader.NextResultAsync());

        return string.Join('\n', rows).Trim();
    }

    /// <summary>Stores failures directly, with a subject of their own each: the stream's name and a number from 1.</summary>
    public Task AddFailuresAsync(string stream, int count) =>
        QueryAsync(
            $"""
            INSERT INTO "Failures"
                ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Subject", "Body")
            SELECT gen_random_uuid(), 'Terminated', '{stream}', 'consumer', number, 1, now(), '{stream}.' || number, 'a'
            FROM generate_series(1, {count}) number
            """);

    /// <summary>Whether a query in this database is waiting in pg_sleep.</summary>
    public async Task<bool> IsSleepingAsync() =>
        await QueryAsync(
            "SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND datname = current_database()") != "0";

    /// <summary>Makes what is sleeping fail. Returns how many there were.</summary>
    public Task<string> CancelSleepAsync() =>
        QueryAsync(
            """
            SELECT count(pg_cancel_backend(pid)) FROM pg_stat_activity
            WHERE wait_event = 'PgSleep' AND datname = current_database()
            """);

    /// <summary>Everything stored, as text.</summary>
    public Task<string> DumpAsync() => server.DumpAsync(name);

    /// <summary>Each recorded action, oldest first, as "action username result".</summary>
    public async Task<string[]> ReadAuditAsync() =>
        (await QueryAsync("""SELECT concat_ws(' ', "Action", "Username", "Result") FROM "AuditEntries" ORDER BY "Id" """))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
