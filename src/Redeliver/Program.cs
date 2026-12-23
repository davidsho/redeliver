using NATS.Client.Core;

using Redeliver;

var builder = WebApplication.CreateBuilder(args);

WebApplication app;
try
{
    var settings = NatsSettings.Read(builder.Configuration);
    builder.Services.AddSingleton(services =>
        settings.CreateConnection(services.GetRequiredService<ILoggerFactory>()));
    builder.Services.AddSingleton<ConnectionCheck>();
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
app.MapGet("/api/connection", (ConnectionCheck check, CancellationToken cancellationToken) =>
    check.RunAsync(cancellationToken));

await app.RunAsync();
return 0;
