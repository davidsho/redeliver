using Microsoft.EntityFrameworkCore;

using NATS.Client.Core;

using Npgsql;

using Redeliver;

var builder = WebApplication.CreateBuilder(args);
// Otherwise they log every command, and the database is checked every few seconds.
builder.Logging.AddFilter("Npgsql", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
// EF Core logs these each time and then throws them. Redeliver logs what it catches, once.
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Connection", LogLevel.None);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.None);

WebApplication app;
try
{
    var natsSettings = NatsSettings.Read(builder.Configuration);
    var postgresSettings = PostgresSettings.Read(builder.Configuration);
    builder.Services.AddSingleton(services =>
        natsSettings.CreateConnection(services.GetRequiredService<ILoggerFactory>()));
    builder.Services.AddSingleton(services =>
        postgresSettings.CreateDataSource(services.GetRequiredService<ILoggerFactory>()));
    builder.Services.AddDbContextFactory<RedeliverDbContext>((services, options) =>
        options.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>()));
    builder.Services.AddSingleton<ConnectionCheck>();
    builder.Services.AddSingleton<DatabaseCheck>();
    builder.Services.AddHostedService<DatabasePreparation>();
    app = builder.Build();

    // Created now rather than on the first request, so that an address it can't use stops the app.
    app.Services.GetRequiredService<NatsConnection>();
}
catch (InvalidSettingException problem)
{
    await Console.Error.WriteLineAsync(problem.Message);
    return 1;
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/connection", async (
    ConnectionCheck natsCheck, DatabaseCheck databaseCheck, CancellationToken cancellationToken) =>
{
    // At the same time, so that a slow one doesn't delay the other's answer past the time the page waits.
    var nats = natsCheck.RunAsync(cancellationToken);
    var database = databaseCheck.RunAsync(cancellationToken);
    await Task.WhenAll(nats, database);
    return new Connections(await nats, await database);
});

await app.RunAsync();
return 0;
