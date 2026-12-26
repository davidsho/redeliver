using System.Net;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Reading and replaying messages that NATS removed as soon as they were terminated.</summary>
public sealed class CopyTests : CopyTest
{
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_message_terminated_in_a_copied_stream_can_be_read_and_replayed(StreamConfigRetention retention)
    {
        await CreateOrdersAsync(retention);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        // While Redeliver is stopped, so that it can't read the message before NATS removes it from the stream.
        await StopAppAsync();
        await Services.PublishAsync("ORDERS.created", "paid"u8.ToArray(), new NatsHeaders { ["Customer"] = "7" });
        await Services.TerminateNextAsync("ORDERS", "billing");
        await WaitUntilEmptyAsync();

        await StartAppWithCopiesAsync();

        var failure = (await List.WaitForCountAsync(1, FailureList.TimeToRecover)).ShouldHaveSingleItem();
        failure.Subject.ShouldBe("ORDERS.created");
        var message = (await List.OpenAsync(failure.Id)).Message.ShouldNotBeNull();
        message.Body.Text.ShouldBe("paid");
        message.Headers.ShouldBe([new ReportedHeader("Customer", "7")]);
        (await List.ReplayAsync(failure.Id)).Status.ShouldBe(HttpStatusCode.OK);
        var replayed = await Services.NextAsync("ORDERS", "billing");
        replayed.Data.ShouldBe("paid"u8.ToArray());
        replayed.Headers!["Customer"].ToString().ShouldBe("7");
    }

    [Fact]
    public async Task Nothing_is_copied_unless_configured()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppAsync();
        await TerminateAsync(1);

        await AssertListsSequencesAsync(1);

        (await ReadCopiesAsync()).ShouldBeEmpty();
        (await ExistsAsync(Copy)).ShouldBeFalse();
        (await ListConsumersAsync()).ShouldBe(["billing"]);
        (await List.ReadAsync()).Failures.ShouldHaveSingleItem().IsMessageAvailable.ShouldBeFalse();
    }

    [Fact]
    public async Task Receivers_leave_out_the_consumer_that_makes_the_copy()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        await TerminateAsync(1);
        var failure = (await List.WaitForCountAsync(1, FailureList.TimeToAppear)).ShouldHaveSingleItem();

        (await List.ReadReceiversAsync(failure.Id)).Select(receiver => receiver.ToString())
            .ShouldBe(["ORDERS: billing", $"{Copy}: "], ignoreOrder: true);
    }

    [Fact]
    public async Task Copies_are_not_listed_as_streams_and_cannot_be_browsed()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();

        var streams = new StreamBrowser(Browser!);
        (await streams.ListAsync()).Select(stream => stream.Name).ShouldBe(["ORDERS"]);
        (await streams.AskAsync($"/api/streams/{Copy}/messages")).Status.ShouldBe(HttpStatusCode.NotFound);
    }
}
