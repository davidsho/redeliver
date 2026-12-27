using Redeliver.Tests.Integration.Scenarios.Drivers;

using Reqnroll;

namespace Redeliver.Tests.Integration.Scenarios.Steps;

[Binding]
public sealed class FailureSteps(ServiceDriver services, FailureListDriver failures, DatabaseDriver database)
{
    [Given("the stream {string} with a consumer {string} that allows {int} deliveries")]
    public async Task GivenTheStreamWithAConsumerAsync(string stream, string consumer, int deliveries)
    {
        await database.StartPostgresAsync();
        await failures.RequireEmptyListAsync();
        await services.CreateStreamAsync(stream);
        await services.AddConsumerAsync(consumer, deliveries);
    }

    [Given("{string} also has a consumer {string} that allows {int} deliveries")]
    public Task GivenTheStreamAlsoHasAConsumerAsync(string stream, string consumer, int deliveries) =>
        services.AddConsumerAsync(consumer, deliveries, stream);

    [Given("{string} also has a consumer {string} that takes only {string}")]
    public Task GivenTheStreamAlsoHasAConsumerThatTakesOnlyAsync(string stream, string consumer, string subject) =>
        services.AddFilteredConsumerAsync(stream, consumer, subject);

    [Given("the work queue {string} with a consumer {string}")]
    public async Task GivenTheWorkQueueWithAConsumerAsync(string stream, string consumer)
    {
        await failures.RequireEmptyListAsync();
        await services.CreateWorkQueueAsync(stream, consumer);
    }

    [Given("{string} has terminated a message, which is in the list")]
    public async Task GivenHasTerminatedAMessageAsync(string consumer)
    {
        await services.TerminateAsync([consumer]);
        await failures.RequireFailuresInAsync(consumer);
    }

    [Given("{string} has terminated messages sent to {string} and {string}")]
    public async Task GivenHasTerminatedMessagesSentToAsync(string consumer, string first, string second)
    {
        await services.TerminateAsync([consumer], first);
        await services.TerminateAsync([consumer], second);
        await failures.RequireSubjectsAsync(first, second);
    }

    [Given("an Operator has discarded the failure")]
    public Task GivenAnOperatorHasDiscardedTheFailureAsync() => failures.DiscardAsOperatorAsync();

    [Given("a service listens to {string}, which no stream stores")]
    public Task GivenAServiceListensAsync(string subject) => services.ListenAsync(subject);

    [Given("PostgreSQL is down")]
    public Task GivenPostgresIsDownAsync() => database.StopPostgresAsync();

    [When("{string} fails to handle a message sent to {string}")]
    public Task WhenFailsToHandleAMessageAsync(string consumer, string subject) =>
        services.FailUntilTheLimitAsync(consumer, subject);

    [When("{string} terminates a message sent to {string} because {string}")]
    public Task WhenTerminatesAMessageAsync(string consumer, string subject, string reason) =>
        services.TerminateAsync([consumer], subject, reason);

    [When("{string} and {string} both terminate the same message")]
    public Task WhenBothTerminateTheSameMessageAsync(string first, string second) =>
        services.TerminateAsync([first, second]);

    [When("{string} terminates {int} messages")]
    public async Task WhenTerminatesMessagesAsync(string consumer, int count)
    {
        for (var message = 0; message < count; message++)
        {
            await services.TerminateAsync([consumer]);
        }
    }

    [When("the original message is deleted from {string}")]
    public Task WhenTheOriginalMessageIsDeletedAsync(string stream) => services.DeleteLastMessageAsync(stream);

    [When("an Operator replays the failure")]
    public Task WhenAnOperatorReplaysTheFailureAsync() => failures.ReplayAsOperatorAsync();

    [When("an Operator replays all open failures with the subject {string}")]
    public Task WhenAnOperatorReplaysAllAsync(string subject) => failures.ReplayAllAsOperatorAsync(subject);

    [When("a Publisher changes the body to {string} and sends the copy to {string}")]
    public Task WhenAPublisherSendsAnEditedCopyAsync(string body, string subject) =>
        failures.SendEditedCopyAsPublisherAsync(body, subject);

    [When("a Publisher accepts that nothing confirms it, and sends the copy {string} to {string}")]
    public Task WhenAPublisherSendsACopyWithoutConfirmationAsync(string body, string subject) =>
        failures.SendEditedCopyAsPublisherAsync(body, subject, withoutStream: true);

    [When("a Publisher writes the message {string} and sends it to {string}")]
    public Task WhenAPublisherSendsANewMessageAsync(string body, string subject) =>
        failures.SendNewMessageAsPublisherAsync(body, subject);

    [When("an Operator discards the failure because {string}")]
    public Task WhenAnOperatorDiscardsTheFailureAsync(string reason) => failures.DiscardAsOperatorAsync(reason);

    [When("the Operator reopens the failure")]
    public Task WhenTheOperatorReopensTheFailureAsync() => failures.ReopenAsync();

    [When("PostgreSQL comes back")]
    public Task WhenPostgresComesBackAsync() => database.StartPostgresAsync();

    [When("the list is filtered by the subject {string}")]
    public Task WhenTheListIsFilteredByTheSubjectAsync(string subject) => failures.FilterBySubjectAsync(subject);

    [Then("the list shows the failure in {string} within 5 seconds, after {int} deliveries")]
    public Task ThenTheListShowsTheFailureAfterDeliveriesAsync(string consumer, int deliveries) =>
        failures.AssertReachedLimitAsync(services.LastMessage, consumer, deliveries);

    [Then("the list shows the failure in {string} within 5 seconds, with the reason {string}")]
    public Task ThenTheListShowsTheFailureWithTheReasonAsync(string consumer, string reason) =>
        failures.AssertTerminatedAsync(services.LastMessage, consumer, reason);

    [Then("the list shows one failure in {string} and one in {string}")]
    public Task ThenTheListShowsOneFailureInEachAsync(string first, string second) =>
        failures.AssertFailuresInAsync(first, second);

    [Then("Redeliver still has its copy of the message")]
    public Task ThenRedeliverStillHasItsCopyAsync() => failures.AssertCopyIsKeptAsync(services.LastMessage);

    [Then("opening the failure shows the message's subject and body")]
    public Task ThenOpeningTheFailureShowsTheMessageAsync() => failures.AssertOpensAsync(services.LastMessage);

    [Then("opening the failure says that its message is no longer available")]
    public Task ThenOpeningTheFailureSaysThatItsMessageIsNoLongerAvailableAsync() =>
        failures.AssertOpensWithoutMessageAsync();

    [Then("the failure shows that {string} in {string} would receive the message, and no other consumer")]
    public Task ThenTheFailureShowsWhoWouldReceiveTheMessageAsync(string consumer, string stream) =>
        failures.AssertOnlyReceiverAsync(stream, consumer);

    [Then("{string} receives the same message again")]
    public Task ThenReceivesTheSameMessageAgainAsync(string consumer) => services.AssertReceivesAgainAsync(consumer);

    [Then("{string} receives another message sent to {string}")]
    public Task ThenReceivesAnotherMessageAsync(string consumer, string subject) =>
        services.AssertReceivesSubjectAsync(consumer, subject);

    [Then("the job finishes with {int} message sent")]
    public Task ThenTheJobFinishesAsync(int sent) => failures.AssertJobFinishesAsync(sent);

    [Then("only the failure of the message sent to {string} is still open")]
    public Task ThenOnlyTheFailureIsStillOpenAsync(string subject) => failures.AssertOnlyOpenAsync(subject);

    [Then("{string} receives the message {string}")]
    public Task ThenReceivesTheMessageAsync(string consumer, string body) => services.AssertReceivesAsync(consumer, body);

    [Then("Redeliver says that nobody received the copy")]
    public void ThenRedeliverSaysThatNobodyReceivedTheCopy() => failures.AssertCopyNotReceived();

    [Then("Redeliver says that the copy was sent, but not that it was stored")]
    public void ThenRedeliverSaysThatTheCopyWasSent() => failures.AssertCopySentWithoutConfirmation();

    [Then("the service receives the message {string}")]
    public Task ThenTheServiceReceivesTheMessageAsync(string body) => services.AssertHeardAsync(body);

    [Then("Redeliver refuses to send the copy")]
    public void ThenRedeliverRefusesToSendTheCopy() => failures.AssertCopyRefused();

    [Then("the failure is still open")]
    public Task ThenTheFailureIsStillOpenAsync() => failures.AssertOpenAsync();

    [Then("the original message is still in {string}")]
    public Task ThenTheOriginalMessageIsStillInAsync(string stream) => services.AssertStillStoredAsync(stream);

    [Then("the failure is no longer open, but replayed")]
    public Task ThenTheFailureIsReplayedAsync() => failures.AssertNoLongerOpenButAsync("replayed");

    [Then("the failure is no longer open, but discarded")]
    public Task ThenTheFailureIsDiscardedAsync() => failures.AssertNoLongerOpenButAsync("discarded");

    [Then("the failure is open again")]
    public Task ThenTheFailureIsOpenAgainAsync() => failures.AssertOpenAgainAsync();

    [Then("it shows only the failure of the message sent to {string}")]
    public void ThenItShowsOnlyTheFailureOfTheMessageSentTo(string subject) => failures.AssertFilteredTo(subject);

    [Then("the list shows the failure in {string}, whose message is no longer available")]
    public Task ThenTheListShowsTheFailureWithoutItsMessageAsync(string consumer) =>
        failures.AssertMessageNotAvailableAsync(consumer);

    [Then("the list shows the {int} failures in {string}, each once")]
    public Task ThenTheListShowsTheFailuresEachOnceAsync(int count, string consumer) =>
        failures.AssertFailuresInAsync([.. Enumerable.Repeat(consumer, count)]);
}
