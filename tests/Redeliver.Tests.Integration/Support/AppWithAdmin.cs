using System.Diagnostics;

using Microsoft.Extensions.DependencyInjection;

using Redeliver.Failures;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>An app and database shared by a class of tests, with an Admin already set up.</summary>
public class AppWithAdmin : IAsyncLifetime
{
    public const string Admin = "admin";
    public const string Password = "correct horse battery";

    public RedeliverApp App { get; private set; } = null!;

    public PostgresDatabase Postgres { get; private set; } = null!;

    /// <summary>What ALLOWED_SUBJECTS is set to.</summary>
    protected virtual string AllowedSubjects => "";

    /// <summary>What METRICS_PORT is set to, if anything.</summary>
    protected virtual int? MetricsPort => null;

    public async ValueTask InitializeAsync()
    {
        Postgres = await PostgresDatabase.CreateAsync();
        App = await RedeliverApp.StartNewAsync(
            Postgres.ConnectionString, allowedSubjects: AllowedSubjects, metricsPort: MetricsPort,
            singleSignOn: await SetUpProviderAsync());
        Prepare(App);
        using var browser = new Browser(App);
        (await browser.SetUpAsync(await App.ReadSetupCodeAsync(), Admin, Password)).Status
            .ShouldBe(System.Net.HttpStatusCode.NoContent);
        await CompleteAsync();
        await WaitUntilCapturingAsync();
    }

    /// <summary>Adds a user with the Admin's password, which isn't temporary as it would be if an Admin added them.</summary>
    public Task AddUserAsync(string username, string role) =>
        Postgres.QueryAsync(
            $"""
            INSERT INTO "Users" ("Id", "Username", "NormalisedUsername", "PasswordHash", "Role")
            SELECT gen_random_uuid(), '{username}', upper('{username}'), "PasswordHash", '{role}'
            FROM "Users" WHERE "Username" = '{Admin}'
            """);

    /// <summary>Stores a failure directly, for what no consumer could announce. The body is SQL.</summary>
    public async Task<long> AddFailureAsync(
        string stream, string subject, string body = "'a'", string age = "0 days", byte[]? headers = null) =>
        long.Parse(
            await Postgres.QueryAsync(
                $"""
                INSERT INTO "Failures"
                    ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Subject", "Body", "Headers")
                VALUES (gen_random_uuid(), 'Terminated', '{stream}', 'consumer', 1, 1, now() - interval '{age}', '{subject}', {body},
                    {(headers is null ? "NULL" : $"decode('{Convert.ToHexString(headers)}', 'hex')")})
                RETURNING "Id"
                """),
            System.Globalization.CultureInfo.InvariantCulture);

    public virtual async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs before anything uses the app, and so before it starts.</summary>
    protected virtual void Prepare(RedeliverApp app)
    {
    }

    /// <summary>Returns the settings of single sign-on, if it is on.</summary>
    protected virtual Task<SingleSignOnVariables?> SetUpProviderAsync() => Task.FromResult<SingleSignOnVariables?>(null);

    /// <summary>Runs once the app has started and its address is known.</summary>
    protected virtual Task CompleteAsync() => Task.CompletedTask;

    /// <summary>
    /// Capture starts a moment after the app. This asks the app itself and not its API, because signing in would leave
    /// a session and an audit entry that a test might count.
    /// </summary>
    private async Task WaitUntilCapturingAsync()
    {
        var capture = App.Services.GetRequiredService<FailureCapture>();
        var waited = Stopwatch.StartNew();
        while (capture.Status.State != CaptureState.Running)
        {
            waited.Elapsed.ShouldBeLessThan(FailureList.TimeToRecover, $"Capture is {capture.Status.State}");
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }
    }
}
