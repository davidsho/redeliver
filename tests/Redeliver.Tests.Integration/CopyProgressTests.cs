using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What the page is told about how each copy is doing.</summary>
public sealed class CopyProgressTests : CopyTest
{
    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task Shows_how_far_behind_a_copy_is_how_much_its_stream_holds_and_the_space_it_uses(
        StreamConfigRetention retention)
    {
        await CreateOrdersAsync(retention);
        // The copy starts after these, which doesn't make it behind.
        await TerminateAsync(5);
        await StartAppWithCopiesAsync();
        await WaitUntilCopyingAsync();
        (await ReadCopiesAsync()).ShouldBe([new ReportedCopy("ORDERS", null, new ReportedProgress(0, 0, 0))]);

        await TerminateAsync(1);
        var copied = (await WaitForCopiesAsync(
            copies => copies[0].Progress is { Bytes: > 0, Behind: 0, Held: 0 }))[0].Progress!;
        copied.Bytes.ShouldBe((await ReadInfoAsync(Copy)).State.Bytes);

        await PauseCopyingAsync();
        await TerminateAsync(3);
        (await WaitForCopiesAsync(copies => copies[0].Progress is { Behind: 3 }))[0].Progress
            .ShouldBe(new ReportedProgress(3, 3, copied.Bytes));
    }

    /// <summary>The stream's last sequence is then far past the last one that can be copied.</summary>
    [Fact]
    public async Task A_copy_that_starts_when_only_an_old_message_is_left_is_not_behind()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await Services.PublishAsync("ORDERS.created", [1]);
        // The app has it but isn't done with it.
        await Services.NextAsync("ORDERS", "billing");
        await TerminateAsync(10);

        await StartAppWithCopiesAsync();
        await WaitForCopiesAsync(copies => copies[0].Progress is { Bytes: > 0, Held: 0 });

        (await ReadInfoAsync(Copy)).State.Messages.ShouldBe(1);
        (await ReadCopiesAsync())[0].Progress.ShouldNotBeNull().Behind.ShouldBe(0);
    }

    [Fact]
    public async Task Shows_why_NATS_cannot_copy_a_stream_at_its_consumer_limit()
    {
        await CreateOrdersAsync(StreamConfigRetention.Workqueue, orders => orders.MaxConsumers = 1);

        await StartAppWithCopiesAsync();

        if ((await Nats.ReadVersionAsync()).StartsWith("2.14.", StringComparison.Ordinal))
        {
            (await WaitForCopiesAsync(copies => copies[0].Problem is not null))[0]
                .ShouldBe(new ReportedCopy("ORDERS", "NATS can't copy ORDERS: maximum consumers limit reached.", null));
        }
        else
        {
            await WaitUntilCopyingAsync();
        }
    }
}
