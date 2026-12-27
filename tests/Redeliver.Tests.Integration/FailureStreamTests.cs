using System.Diagnostics;
using System.Net;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>How capture gets on with the account's other streams, and with limited permissions.</summary>
public sealed class FailureStreamTests : CopyTest
{
    [Fact]
    public async Task A_failure_never_shows_the_message_of_a_stream_that_was_created_later()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await StopAppAsync();
        await TerminateAsync(1);

        // The new stream's first message has the same sequence as the one that failed.
        await CreateOrdersAsync();
        await Services.PublishAsync("ORDERS.other", [2]);
        await StartAppAsync();

        var failure = (await List.WaitForCountAsync(1, FailureList.TimeToRecover)).ShouldHaveSingleItem();
        failure.IsMessageAvailable.ShouldBeFalse();
        failure.Subject.ShouldBeNull();
    }

    [Fact]
    public async Task A_failure_whose_stream_was_deleted_is_listed_without_its_message()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await StopAppAsync();
        await TerminateAsync(1);

        await Services.DeleteStreamIfAnyAsync("ORDERS");
        await StartAppAsync();

        (await List.WaitForCountAsync(1, FailureList.TimeToRecover)).ShouldHaveSingleItem()
            .IsMessageAvailable.ShouldBeFalse();
    }

    [Theory]
    [InlineData("$JS.EVENT.ADVISORY.>")]
    [InlineData("$JS.EVENT.ADVISORY.CONSUMER.MSG_TERMINATED.ORDERS.*")]
    public async Task Another_stream_that_records_announcements_is_named_and_capture_starts_once_it_is_gone(
        string subject)
    {
        await Services.JetStream.CreateStreamAsync(new StreamConfig("AUDIT", [subject]), Cancellation);
        await StartAppAsync(captureState: "blockedByStream");

        (await List.ReadAsync()).Capture.ShouldBe(new ReportedCapture("blockedByStream", "AUDIT"));
        (await Browser!.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK, "the rest should still work");

        await Services.DeleteStreamIfAnyAsync("AUDIT");
        (await List.WaitForCaptureStateAsync("running")).Capture.ShouldBe(new ReportedCapture("running", null));
    }

    [Fact]
    public async Task A_stream_that_happens_to_have_the_same_name_is_left_alone()
    {
        await Services.JetStream.CreateStreamAsync(new StreamConfig(OwnStream, ["theirs.>"]), Cancellation);

        await StartAppAsync(captureState: "blockedByStream");

        (await List.ReadAsync()).Capture.Stream.ShouldBe(OwnStream);
        var theirs = (await Services.JetStream.GetStreamAsync(OwnStream, cancellationToken: Cancellation)).Info;
        theirs.Config.Subjects.ShouldBe(["theirs.>"]);
        theirs.State.ConsumerCount.ShouldBe(0);
    }

    [Fact]
    public async Task Capture_carries_on_after_its_stream_is_deleted()
    {
        await StartAppAsync();
        await CreateOrdersAsync();

        await Services.DeleteStreamIfAnyAsync(OwnStream);
        await WaitUntilRecordingAsync();
        await TerminateAsync(1);

        await AssertListsSequencesAsync(1);
    }

    [Fact]
    public async Task Redeliver_needs_only_the_NATS_permissions_in_the_README()
    {
        await Nats.RestartWithConfigAsync(
            $$"""
            jetstream { store_dir: /tmp/limited }
            no_auth_user: redeliver
            authorization {
              users: [
                { user: team, password: team }
                { user: redeliver, password: redeliver, permissions: {
                    publish: [{{string.Join(", ", ReadPermissions("Publish").Concat(ReadPermissions("Publish, to copy ORDERS")))}}]
                    subscribe: [{{string.Join(", ", ReadPermissions("Subscribe"))}}]
                } }
              ]
            }
            """);
        await Services.DisposeAsync();
        Services = new Services(NatsOpts.Default with
        {
            Url = Nats.Url,
            AuthOpts = NatsAuthOpts.Default with { Username = "team", Password = "team" }
        });
        await CreateOrdersAsync(StreamConfigRetention.Workqueue);
        await StartAppWithCopiesAsync(megabytes: "2");
        await WaitUntilCopyingAsync();
        await RestartWithCopiesAsync(megabytes: "1");
        await StopAppAsync();
        await StartAppAsync();
        await WaitUntilGoneAsync(Copy);
        await CreateOrdersAsync();

        await TerminateAsync(1);

        await AssertListsSequencesAsync(1);
        var own = await Services.JetStream.GetStreamAsync(OwnStream, cancellationToken: Cancellation);
        own.Info.State.Messages.ShouldBe(0, "the announcement should have been acknowledged");
        var streams = new StreamBrowser(Browser!);
        (await streams.ListAsync()).ShouldBe([new ReportedStreamSummary("ORDERS", 1)]);
        (await streams.ReadPageAsync("ORDERS")).Sequences.ShouldBe([1]);
        (await streams.OpenAsync("ORDERS", 1)).Message.Subject.ShouldBe("ORDERS.created");
        var failure = (await List.ReadAsync()).Failures.ShouldHaveSingleItem();
        (await List.ReadReceiversAsync(failure.Id)).ShouldHaveSingleItem().ToString().ShouldBe("ORDERS: billing");
    }

    /// <summary>The page waits 10 seconds for an answer.</summary>
    [Fact]
    public async Task Reading_streams_says_why_it_fails_within_10_seconds_when_NATS_does_not_answer()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await Nats.FreezeAsync();

        foreach (var path in new[] { "", "/ORDERS/messages", "", "/ORDERS/messages" })
        {
            var asked = Stopwatch.StartNew();
            var answer = await new StreamBrowser(Browser!).AskAsync($"/api/streams{path}");

            answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
            answer.Detail.ShouldNotBeNull().ShouldContain("NATS");
            asked.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
        }

        App!.Log.ShouldContain(entry => entry.Category == "Redeliver.ConnectionCheck" && entry.Exception != null);
        App.Log.ShouldNotContain(entry => entry.Category == "Redeliver.Streams.AccountStreams");
    }

    /// <summary>Once for each kind of request, because every open page asks again every few seconds.</summary>
    [Fact]
    public async Task The_log_says_once_why_streams_cannot_be_read_when_NATS_answers()
    {
        await StartAppAsync();
        await Nats.RestartAsync(NatsServer.WithoutJetStream);
        (await App!.WaitForConnectionStateAsync("jetStreamNotAvailable")).State.ShouldBe("jetStreamNotAvailable");

        foreach (var path in new[] { "", "/ORDERS/messages", "", "/ORDERS/messages" })
        {
            (await new StreamBrowser(Browser!).AskAsync($"/api/streams{path}")).Status
                .ShouldBe(HttpStatusCode.ServiceUnavailable);
        }

        App.Log.Count(entry => entry.Category == "Redeliver.Streams.AccountStreams").ShouldBe(2);
    }

    /// <summary>The subjects in the README's table row, quoted for the server's configuration.</summary>
    private static IEnumerable<string> ReadPermissions(string row)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Redeliver.slnx")))
        {
            folder = folder.Parent!;
        }

        return File.ReadLines(Path.Combine(folder.FullName, "README.md"))
            .Single(line => line.StartsWith($"| {row} |", StringComparison.Ordinal))
            .Split('`').Where((_, index) => index % 2 == 1)
            .Select(subject => $"\"{subject}\"");
    }
}
