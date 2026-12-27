using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Reads the list of failures as a signed-in Viewer, and changes them as an Operator or a Publisher.</summary>
public sealed class FailureListDriver(RedeliverApp app, PostgresDatabase postgres) : IDisposable
{
    private readonly Browser _browser = new(app);

    private ReportedFailures? _filtered;
    private Answer? _copy;
    private long? _job;

    private Answer Copy =>
        _copy ?? throw new InvalidOperationException("No earlier step in the scenario sent an edited copy.");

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

    public async Task RequireSubjectsAsync(params string[] subjects) =>
        (await List.WaitForCountAsync(subjects.Length, FailureList.TimeToAppear)).Select(failure => failure.Subject)
            .ShouldBe(subjects, ignoreOrder: true, "Precondition failed: the failures should be in the list");

    public async Task FilterBySubjectAsync(string subject) =>
        _filtered = await List.ReadAsync($"?subject={Uri.EscapeDataString(subject)}");

    public void AssertFilteredTo(string subject) =>
        (_filtered ?? throw new InvalidOperationException("No earlier step in the scenario filtered the list."))
            .Failures.ShouldHaveSingleItem().Subject.ShouldBe(subject);

    public async Task AssertOpensAsync(SentMessage message)
    {
        var opened = await OpenOnlyFailureAsync();
        opened.Failure.Subject.ShouldBe(message.Subject);
        opened.Message.ShouldNotBeNull().Body.Text.ShouldBe(message.Body);
    }

    public async Task AssertOnlyReceiverAsync(string stream, string consumer)
    {
        var failure = (await List.ReadAsync()).Failures.ShouldHaveSingleItem();
        var receiver = (await List.ReadReceiversAsync(failure.Id)).ShouldHaveSingleItem();
        receiver.Stream.ShouldBe(stream);
        receiver.Consumers.ShouldBe([consumer]);
    }

    public async Task ReplayAsOperatorAsync()
    {
        await postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Operator' """);
        var answer = await List.ReplayAsync((await List.ReadAsync()).Failures.ShouldHaveSingleItem().Id);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
    }

    public async Task ReplayAllAsOperatorAsync(string subject)
    {
        await postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Operator' """);
        _job = await new BulkReplayJobs(_browser).StartAsync($"?status=open&subject={Uri.EscapeDataString(subject)}");
    }

    public async Task AssertJobFinishesAsync(int sent)
    {
        var id = _job ?? throw new InvalidOperationException("No earlier step in the scenario started a job.");
        var job = await new BulkReplayJobs(_browser).WaitUntilEndedAsync(id);
        job.State.ShouldBe("finished");
        job.Counts.ShouldBe((sent, 0, 0, 0));
    }

    public async Task AssertOnlyOpenAsync(string subject) =>
        (await List.ReadAsync("?status=open")).Failures.ShouldHaveSingleItem().Subject.ShouldBe(subject);

    public async Task SendEditedCopyAsPublisherAsync(string body, string subject, bool withoutStream = false)
    {
        await postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Publisher' """);
        var failure = (await List.ReadAsync()).Failures.ShouldHaveSingleItem();
        _copy = await new EditForm(_browser).SendFromFailureAsync(
            failure.Id, new { subject, headers = Array.Empty<object>(), body, withoutStream }, failure.Version);
    }

    public async Task SendNewMessageAsPublisherAsync(string body, string subject)
    {
        await postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Publisher' """);
        var answer = await new EditForm(_browser).SendNewAsync(new { subject, headers = Array.Empty<object>(), body });
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
    }

    /// <summary>Checks the reason too, because someone without the role gets the same status.</summary>
    public void AssertCopyRefused()
    {
        Copy.Status.ShouldBe(HttpStatusCode.Forbidden, Copy.Body);
        Copy.Detail.ShouldNotBeNull().ShouldContain("ALLOWED_SUBJECTS");
    }

    public void AssertCopyNotReceived()
    {
        Copy.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, Copy.Body);
        Copy.Detail.ShouldNotBeNull().ShouldContain("nobody received the message");
    }

    public void AssertCopySentWithoutConfirmation()
    {
        Copy.Status.ShouldBe(HttpStatusCode.OK, Copy.Body);
        Copy.Read("stream").ShouldBeNullOrEmpty();
    }

    public async Task DiscardAsOperatorAsync(string? reason = null)
    {
        await postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Operator' """);
        var answer = await List.DiscardAsync((await List.ReadAsync()).Failures.ShouldHaveSingleItem().Id, reason);
        answer.Status.ShouldBe(HttpStatusCode.NoContent, answer.Body);
    }

    public async Task ReopenAsync()
    {
        var discarded = (await List.ReadAsync("?status=discarded")).Failures.ShouldHaveSingleItem();
        var answer = await List.ReopenAsync(discarded.Id);
        answer.Status.ShouldBe(HttpStatusCode.NoContent, answer.Body);
    }

    public async Task AssertNoLongerOpenButAsync(string status)
    {
        (await List.ReadAsync("?status=open")).Failures.ShouldBeEmpty();
        (await List.ReadAsync($"?status={status}")).Failures.ShouldHaveSingleItem();
    }

    public async Task AssertOpenAsync() =>
        (await List.ReadAsync("?status=open")).Failures.ShouldHaveSingleItem();

    public async Task AssertOpenAgainAsync()
    {
        (await List.ReadAsync("?status=open")).Failures.ShouldHaveSingleItem();
        (await List.ReadAsync("?status=discarded")).Failures.ShouldBeEmpty();
    }

    public async Task AssertOpensWithoutMessageAsync()
    {
        var opened = await OpenOnlyFailureAsync();
        opened.Failure.IsMessageAvailable.ShouldBeFalse();
        opened.Message.ShouldBeNull();
    }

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

    private async Task<OpenedFailure> OpenOnlyFailureAsync() =>
        await List.OpenAsync((await List.ReadAsync()).Failures.ShouldHaveSingleItem().Id);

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
