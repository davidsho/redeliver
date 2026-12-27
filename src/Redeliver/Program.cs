using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

using NATS.Client.Core;
using NATS.Client.JetStream;

using Npgsql;

using Redeliver;
using Redeliver.Accounts;
using Redeliver.Audit;
using Redeliver.BulkReplays;
using Redeliver.Copies;
using Redeliver.Editing;
using Redeliver.Failures;
using Redeliver.Health;
using Redeliver.Metrics;
using Redeliver.Receivers;
using Redeliver.SingleSignOn;
using Redeliver.Streams;

var builder = WebApplication.CreateBuilder(args);
if (args is [SelfCheck.Argument])
{
    return await SelfCheck.RunAsync(builder.Configuration);
}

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
    builder.Services.AddSingleton(FailureSettings.Read(builder.Configuration));
    builder.Services.AddSingleton(CopySettings.Read(builder.Configuration));
    builder.Services.AddSingleton(AuditSettings.Read(builder.Configuration));
    builder.Services.AddSingleton(AllowedSubjects.Read(builder.Configuration));
    builder.Services.AddSingleton(MetricsSettings.Read(builder.Configuration));
    var singleSignOn = SingleSignOnSettings.Read(builder.Configuration);
    builder.Services.AddSingleton(singleSignOn);
    builder.Services.AddSingleton<NatsClientLog>();
    builder.Services.AddSingleton(services =>
        natsSettings.CreateConnection(services.GetRequiredService<NatsClientLog>()));
    builder.Services.AddSingleton(services =>
        postgresSettings.CreateDataSource(services.GetRequiredService<ILoggerFactory>()));
    builder.Services.AddDbContextFactory<RedeliverDbContext>((services, options) =>
        options.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>()));
    builder.Services.AddSingleton<ConnectionCheck>();
    builder.Services.AddHostedService<ConnectionWatch>();
    builder.Services.AddSingleton<DatabaseCheck>();
    builder.Services.AddHostedService<DatabasePreparation>();
    builder.Services.AddSingleton<UsableDatabase>();
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<CallerLimit>();
    builder.Services.AddSingleton<SetupCodeIssuer>();
    builder.Services.AddHostedService(services => services.GetRequiredService<SetupCodeIssuer>());
    builder.Services.AddSingleton<AdminSetup>();
    builder.Services.AddSingleton<Sessions>();
    builder.Services.AddSingleton<UserManagement>();
    builder.Services.AddSingleton(services => new NatsJSContext(services.GetRequiredService<NatsConnection>()));
    builder.Services.AddSingleton<PendingAnnouncements>();
    builder.Services.AddSingleton<CompleteLists>();
    builder.Services.AddSingleton<StreamCopies>();
    builder.Services.AddSingleton<CopyRemoval>();
    builder.Services.AddSingleton<CopyUpkeep>();
    builder.Services.AddHostedService(services => services.GetRequiredService<CopyUpkeep>());
    builder.Services.AddSingleton<OriginalMessages>();
    builder.Services.AddSingleton<ReceiverFinder>();
    builder.Services.AddSingleton<MessageSender>();
    builder.Services.AddSingleton<RecordedSends>();
    builder.Services.AddSingleton<Replays>();
    builder.Services.AddSingleton<EditedMessages>();
    builder.Services.AddSingleton<Discards>();
    builder.Services.AddSingleton<BulkReplayRunner>();
    builder.Services.AddHostedService(services => services.GetRequiredService<BulkReplayRunner>());
    builder.Services.AddSingleton<BulkReplayManagement>();
    builder.Services.AddSingleton<CapturedFailures>();
    builder.Services.AddSingleton<MetricsReader>();
    builder.Services.AddSingleton<FailureCapture>();
    builder.Services.AddHostedService(services => services.GetRequiredService<FailureCapture>());
    builder.Services.AddHostedService<Expiry>();
    builder.Services.AddSingleton<AccountStreams>();
    // Not AddAuthentication, which also creates and stores keys to encrypt cookies with. Redeliver's cookie holds only a
    // random token, so it has nothing to encrypt.
    builder.Services.AddAuthenticationCore(options =>
    {
        options.DefaultScheme = SessionAuthentication.SchemeName;
        options.AddScheme<SessionAuthentication>(SessionAuthentication.SchemeName, displayName: null);
    });
    builder.Services.AddWebEncoders();
    if (singleSignOn.Provider is not null)
    {
        builder.Services.AddSingleSignOn(singleSignOn.Provider);
    }

    // A request that doesn't state who may send it needs a session.
    builder.Services.AddAuthorizationBuilder()
        .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<RefusalHandler>();
    // Answers 400 when a request's body is wrong or incomplete, in every environment.
    builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.RespectNullableAnnotations = true;
        options.SerializerOptions.RespectRequiredConstructorParameters = true;
    });
    app = builder.Build();

    // Created now rather than on the first request, so that an address it can't use stops the app.
    app.Services.GetRequiredService<NatsConnection>();
}
catch (InvalidSettingException problem)
{
    return await ExplainAsync(problem);
}

app.Logger.LogVersion();

app.UseExceptionHandler();
app.RefuseChangesFromOtherSites();
app.UseDefaultFiles();
app.UseStaticFiles();
// After the files, because an address that has a handler is never looked for among them, and MapPage handles them all.
app.UseRouting();
// After the page's own files, which anyone may load, because they hold the sign-in form.
app.UseAuthentication();
app.UseAuthorization();
app.MapAccounts();
app.MapSingleSignOn();
app.MapUsers();
app.MapFailures();
app.MapBulkReplays();
app.MapStreams();
app.MapEditing();
app.MapCopies();
app.MapAudit();
// For anyone, because the page has to say why when nobody can sign in.
app.MapGet("/api/connection", Connections.ReadAsync).AllowAnonymous();
app.MapHealth();
app.MapPage();

await using (app)
{
    try
    {
        await app.StartAsync();
        await using var metrics = await MetricsServer.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
    catch (InvalidSettingException problem)
    {
        // Otherwise the background work fails as the app is disposed, and its errors hide this one.
        await app.StopAsync();
        return await ExplainAsync(problem);
    }
}

return 0;

static async Task<int> ExplainAsync(InvalidSettingException problem)
{
    await Console.Error.WriteLineAsync($"Redeliver {AppVersion.Current} can't start: {problem.Message}");
    return 1;
}
