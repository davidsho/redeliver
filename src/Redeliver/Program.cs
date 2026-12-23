using NATS.Client.Core;

using Redeliver;

var builder = WebApplication.CreateBuilder(args);

NatsSettings settings;
try
{
    settings = NatsSettings.Read(builder.Configuration);
}
catch (InvalidSettingException problem)
{
    await Console.Error.WriteLineAsync(problem.Message);
    return 1;
}

builder.Services.AddSingleton(services => new NatsConnection(
    settings.ToOptions(services.GetRequiredService<ILoggerFactory>())));
builder.Services.AddSingleton<ConnectionCheck>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/connection", (ConnectionCheck check, CancellationToken cancellationToken) =>
    check.RunAsync(cancellationToken));

await app.RunAsync();
return 0;
