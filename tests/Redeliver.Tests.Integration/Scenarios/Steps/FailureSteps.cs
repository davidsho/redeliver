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

    [When("PostgreSQL comes back")]
    public Task WhenPostgresComesBackAsync() => database.StartPostgresAsync();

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

    [Then("the list shows the failure in {string}, whose message is no longer available")]
    public Task ThenTheListShowsTheFailureWithoutItsMessageAsync(string consumer) =>
        failures.AssertMessageNotAvailableAsync(consumer);

    [Then("the list shows the {int} failures in {string}, each once")]
    public Task ThenTheListShowsTheFailuresEachOnceAsync(int count, string consumer) =>
        failures.AssertFailuresInAsync([.. Enumerable.Repeat(consumer, count)]);
}
