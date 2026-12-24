using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Reads the list of failures as a signed-in Viewer.</summary>
public sealed class FailureListDriver(RedeliverApp app, PostgresServer postgres) : IDisposable
{
    private readonly Browser _browser = new(app);

    private FailureList List => new(_browser);

    /// <summary>Signs in, creating the account the first time, and removes failures left by earlier scenarios.</summary>
    public async Task RequireEmptyListAsync()
    {
        (await app.WaitForDatabaseStateAsync("connected")).State
            .ShouldBe("connected", "Precondition failed: Redeliver should be connected to PostgreSQL");
        await _browser.SetUpAsync(await app.ReadSetupCodeAsync(), AppWithAdmin.Admin, AppWithAdmin.Password);
        await postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Viewer'; TRUNCATE "Failures" """);
        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status
            .ShouldBe(HttpStatusCode.OK, "Precondition failed: the Viewer should be signed in");
        (await List.WaitForCaptureStateAsync("running")).Capture.State
            .ShouldBe("running", "Precondition failed: Redeliver should be capturing failures");
    }

    public async Task RequireFailuresInAsync(string consumer) =>
        (await List.WaitForCountAsync(1, FailureList.TimeToAppear)).ShouldHaveSingleItem().Consumer
            .ShouldBe(consumer, "Precondition failed: the failure should be in the list");

    public async Task AssertReachedLimitAsync(SentMessage message, string consumer, int deliveries)
    {
        var failure = await AssertListsAsync(message, consumer);
        failure.Kind.ShouldBe("deliveryLimit");
        failure.Deliveries.ShouldBe(deliveries);
        failure.Reason.ShouldBeNull();
    }

    public async Task AssertTerminatedAsync(SentMessage message, string consumer, string reason)
    {
        var failure = await AssertListsAsync(message, consumer);
        failure.Kind.ShouldBe("terminated");
        failure.Deliveries.ShouldBe(1);
        failure.Reason.ShouldBe(reason);
    }

    /// <summary>Allows time to recover, and checks that no more appear than expected.</summary>
    public async Task AssertFailuresInAsync(params string[] consumers)
    {
        var failures = await List.WaitForCountAsync(consumers.Length, FailureList.TimeToRecover);
        failures.Select(failure => failure.Consumer).ShouldBe(consumers, ignoreOrder: true);
        failures.Select(failure => (failure.Consumer, failure.Sequence)).ShouldBeUnique();
    }

    public async Task AssertCopyIsKeptAsync(SentMessage message)
    {
        (await List.ReadAsync()).Failures.ShouldHaveSingleItem().IsMessageAvailable.ShouldBeTrue();
        (await postgres.QueryAsync("""SELECT convert_from("Body", 'UTF8') FROM "Failures" """)).ShouldBe(message.Body);
    }

    public async Task AssertMessageNotAvailableAsync(string consumer)
    {
        var failure = (await List.WaitForCountAsync(1, FailureList.TimeToAppear)).ShouldHaveSingleItem();
        failure.Consumer.ShouldBe(consumer);
        failure.IsMessageAvailable.ShouldBeFalse("The message was removed when it was terminated");
    }

    public void Dispose() => _browser.Dispose();

    private async Task<ReportedFailure> AssertListsAsync(SentMessage message, string consumer)
    {
        var failure = (await List.WaitForCountAsync(1, FailureList.TimeToAppear)).ShouldHaveSingleItem();
        failure.Stream.ShouldBe(message.Stream);
        failure.Consumer.ShouldBe(consumer);
        failure.Sequence.ShouldBe(message.Sequence);
        failure.Subject.ShouldBe(message.Subject);
        failure.IsMessageAvailable.ShouldBeTrue();
        failure.AnnouncedAt.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        return failure;
    }
}
