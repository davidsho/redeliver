using Redeliver.Tests.Integration.Scenarios.Drivers;

using Reqnroll;

namespace Redeliver.Tests.Integration.Scenarios.Steps;

[Binding]
public sealed class MessageSteps(ServiceDriver services, MessageDriver messages)
{
    [Given("the stream {string} holds {int} messages")]
    public async Task GivenTheStreamHoldsMessagesAsync(string stream, int count)
    {
        await messages.RequireViewerAsync();
        await services.CreateStreamAsync(stream);
        await services.SendAsync(count);
    }

    [Given("the stream {string} holds messages sent to {string} and {string}")]
    public async Task GivenTheStreamHoldsMessagesSentToAsync(string stream, string first, string second)
    {
        await messages.RequireViewerAsync();
        await services.CreateStreamAsync(stream);
        await services.SendAsync(first);
        await services.SendAsync(second);
    }

    [Given("message {int} has been deleted from {string}")]
    public Task GivenMessageHasBeenDeletedAsync(int sequence, string stream) =>
        services.DeleteMessageAsync(stream, sequence);

    [Given("the {word} stream {string} with a consumer {string} that has handled message 1 of 4 and is handling message 2")]
    public async Task GivenTheStreamWithABusyConsumerAsync(string retention, string stream, string consumer)
    {
        await messages.RequireViewerAsync();
        await services.CreateBusyStreamAsync(retention, stream, consumer);
    }

    [Given("the Viewer has opened the messages of {string}")]
    public async Task GivenTheViewerHasOpenedTheMessagesAsync(string stream)
    {
        await messages.OpenAsync(stream);
        messages.RequireOpened();
    }

    [Given("Redeliver has created its own stream")]
    public Task GivenRedeliverHasCreatedItsOwnStreamAsync() => services.RequireOwnStreamAsync();

    [When("the Viewer opens the messages of {string}")]
    public Task WhenTheViewerOpensTheMessagesAsync(string stream) => messages.OpenAsync(stream);

    [When("the Viewer goes to the older messages")]
    public Task WhenTheViewerGoesToTheOlderMessagesAsync() => messages.GoToOlderAsync();

    [When("the Viewer goes to the newer messages")]
    public Task WhenTheViewerGoesToTheNewerMessagesAsync() => messages.GoToNewerAsync();

    [When("the Viewer jumps to message {int} in {string}")]
    public Task WhenTheViewerJumpsToMessageAsync(int sequence, string stream) => messages.JumpToAsync(stream, sequence);

    [When("the Viewer jumps to the time that message {int} was stored in {string}")]
    public Task WhenTheViewerJumpsToTheTimeAsync(int sequence, string stream) =>
        messages.JumpToTimeOfAsync(stream, sequence);

    [When("the Viewer filters the messages of {string} by the subject {string}")]
    public Task WhenTheViewerFiltersTheMessagesAsync(string stream, string subject) =>
        messages.FilterAsync(stream, subject);

    [When("the Viewer lists, filters, opens and downloads the messages of {string}")]
    public Task WhenTheViewerReadsEverythingAsync(string stream) => messages.ReadEverythingAsync(stream);

    [When("the stream {string} is deleted")]
    public Task WhenTheStreamIsDeletedAsync(string stream) => services.DeleteStreamAsync(stream);

    [Then("the list of streams shows {string} with {int} messages")]
    public Task ThenTheListOfStreamsShowsAsync(string stream, int count) => messages.AssertListedAsync(stream, count);

    [Then("the page shows messages {int} to {int}")]
    public void ThenThePageShowsMessages(int newest, int oldest) => messages.AssertShows(newest, oldest);

    [Then("the page is at message {int}")]
    public void ThenThePageIsAtMessage(int sequence) => messages.AssertIsAt(sequence);

    [Then("the page shows only the message sent to {string}")]
    public void ThenThePageShowsOnlyTheMessageSentTo(string subject) => messages.AssertShowsOnly(subject);

    [Then("the messages of {string} and the position of {string} are unchanged")]
    public Task ThenTheMessagesAndThePositionAreUnchangedAsync(string stream, string consumer) =>
        services.AssertUnchangedAsync(stream, consumer);

    [Then("{string} receives message {int} next")]
    public Task ThenReceivesMessageNextAsync(string consumer, int sequence) =>
        services.AssertReceivesNextAsync(consumer, sequence);

    [Then("Redeliver says that {string} holds no messages")]
    public void ThenRedeliverSaysThatTheStreamHoldsNoMessages(string stream) => messages.AssertEmpty(stream);

    [Then("Redeliver says that there is no stream {string}")]
    public void ThenRedeliverSaysThatThereIsNoStream(string stream) => messages.AssertNoStream(stream);

    [Then("the list of streams doesn't show Redeliver's own stream")]
    public Task ThenTheListDoesNotShowRedeliversOwnStreamAsync() => messages.AssertNotListedAsync(ServiceDriver.OwnStream);

    [Then("Redeliver says that there is no such stream when the Viewer asks for its own")]
    public Task ThenRedeliverSaysThatThereIsNoSuchStreamAsync() => messages.AssertCannotOpenAsync(ServiceDriver.OwnStream);
}
