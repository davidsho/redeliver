using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What is captured and listed. The tests share one app, so each uses streams of its own.</summary>
public sealed class FailureListTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private static readonly string[] Tags = ["one", "two"];

    private readonly Services _services = new(fixture.App.Nats);
    private readonly Browser _browser = new(fixture.App);

    private FailureList List => new(_browser);

    public async ValueTask InitializeAsync()
    {
        await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);
        (await List.WaitForCaptureStateAsync("running")).Capture.State.ShouldBe("running");
    }

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Operator")]
    [InlineData("Publisher")]
    public async Task Every_role_can_see_the_list(string role)
    {
        await fixture.AddUserAsync($"reads-as-{role}", role);
        using var browser = new Browser(fixture.App);
        await browser.SignInAsync($"reads-as-{role}", AppWithAdmin.Password);

        (await browser.SendAsync(HttpMethod.Get, "/api/failures")).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_copy_holds_the_whole_body_and_every_header_including_repeated_ones()
    {
        await CreateStreamAsync("COPIED");
        // The most that NATS accepts by default is 1 MB, headers included.
        var body = new byte[1_000_000];
        new Random(5).NextBytes(body);
        await _services.PublishAsync("COPIED.a", body, new NatsHeaders { { "Tag", Tags } });

        await _services.TerminateNextAsync("COPIED", "consumer");

        await WaitForFailureInAsync("COPIED");
        (await QueryAsync("COPIED", """encode(sha256("Body"), 'hex')"""))
            .ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body)));
        var headers = await QueryAsync("COPIED", """convert_from("Headers", 'UTF8')""");
        headers.ShouldContain("Tag: one");
        headers.ShouldContain("Tag: two");
    }

    /// <summary>The page asks every 3 seconds, which leaves 2 of the 5 it has to show what is new.</summary>
    [Fact]
    public async Task A_new_failure_is_counted_within_2_seconds()
    {
        await CreateStreamAsync("COUNTED");
        await _services.PublishAsync("COUNTED.a", [1]);
        var loaded = await List.ReadAsync("?stream=COUNTED");

        await _services.TerminateNextAsync("COUNTED", "consumer");
        await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        (await List.ReadChangesAsync($"?stream=COUNTED&after={loaded.LastId}")).New.ShouldBe(1);
        (await List.ReadCountsAsync()).ShouldContain(new ReportedCount("COUNTED", "consumer", 1));
    }

    [Fact]
    public async Task A_message_without_a_body_is_not_mistaken_for_one_that_is_gone()
    {
        await CreateStreamAsync("EMPTY");
        await _services.PublishAsync("EMPTY.a", []);

        await _services.TerminateNextAsync("EMPTY", "consumer");

        (await WaitForFailureInAsync("EMPTY")).IsMessageAvailable.ShouldBeTrue();
        (await QueryAsync("EMPTY", """length("Body")""")).ShouldBe("0");
    }

    [Theory]
    [InlineData(StreamConfigRetention.Workqueue)]
    [InlineData(StreamConfigRetention.Interest)]
    public async Task A_message_that_NATS_removed_when_it_was_terminated_is_listed_as_gone(
        StreamConfigRetention retention)
    {
        var stream = $"REMOVED_{retention}";
        await CreateStreamAsync(stream, retention);
        await _services.PublishAsync($"{stream}.a", [1]);

        await _services.TerminateNextAsync(stream, "consumer");

        var failure = await WaitForFailureInAsync(stream);
        failure.IsMessageAvailable.ShouldBeFalse();
        failure.Subject.ShouldBeNull();
    }

    [Fact]
    public async Task A_reason_that_PostgreSQL_cannot_store_as_it_is_does_not_stop_capture()
    {
        await CreateStreamAsync("ODD");
        await _services.PublishAsync("ODD.a", [1]);

        await _services.TerminateNextAsync("ODD", "consumer", "bad\0reason");

        (await WaitForFailureInAsync("ODD")).Reason.ShouldBe("bad\uFFFDreason");
    }

    [Fact]
    public async Task An_announcement_that_arrives_twice_is_listed_once()
    {
        await CreateStreamAsync("TWICE");
        await _services.PublishAsync("TWICE.a", [1]);
        var id = Guid.NewGuid().ToString();

        await AnnounceAsync("TWICE", id);
        await AnnounceAsync("TWICE", id);
        await AnnounceAsync("AFTER_TWICE", Guid.NewGuid().ToString());

        // They are captured in order, so once the last is listed the second has been dealt with.
        await WaitForFailureInAsync("AFTER_TWICE");
        (await List.ReadAsync()).Failures.Count(failure => failure.Stream == "TWICE").ShouldBe(1);
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Something_else_sent_to_the_announcements_subject_does_not_stop_capture(string text)
    {
        var stream = $"AFTER_{Guid.NewGuid():N}";
        await _services.PublishAsync(
            "$JS.EVENT.ADVISORY.CONSUMER.MSG_TERMINATED.made.up", Encoding.UTF8.GetBytes(text));
        await CreateStreamAsync(stream);
        await _services.PublishAsync($"{stream}.a", [1]);

        await _services.TerminateNextAsync(stream, "consumer");

        await WaitForFailureInAsync(stream);
    }

    /// <summary>Any client that may publish to these subjects can send one, whatever it says.</summary>
    [Theory]
    [InlineData("stream", "a.b")]
    [InlineData("stream", "a b")]
    [InlineData("stream", "*")]
    [InlineData("stream", ">")]
    [InlineData("stream", "")]
    [InlineData("stream", "a\0b")]
    [InlineData("consumer", "a\0b")]
    [InlineData("id", "a\0b")]
    [InlineData("id", "")]
    [InlineData("stream_seq", "0")]
    [InlineData("stream_seq", "-1")]
    public async Task A_forged_announcement_is_ignored_and_does_not_stop_capture(string field, string value)
    {
        var after = $"AFTER_{Guid.NewGuid():N}";
        var forged = CreateAnnouncement("FORGED", Guid.NewGuid().ToString());
        forged[field] = field == "stream_seq" ? long.Parse(value, CultureInfo.InvariantCulture) : value;

        await AnnounceAsync(forged);
        await AnnounceAsync(after, Guid.NewGuid().ToString());

        await WaitForFailureInAsync(after);
        (await List.ReadAsync()).Failures.ShouldNotContain(
            failure => failure.Stream == "FORGED" || failure.Stream == value);
        (await List.WaitForCaptureStateAsync("running")).Capture.State.ShouldBe("running");
    }

    [Fact]
    public async Task A_forged_announcement_with_an_endless_ID_does_not_stop_capture()
    {
        var after = $"AFTER_{Guid.NewGuid():N}";
        var random = new byte[10_000];
        new Random(5).NextBytes(random);

        await AnnounceAsync("ENDLESS", Convert.ToHexString(random));
        await AnnounceAsync(after, Guid.NewGuid().ToString());

        await WaitForFailureInAsync(after);
        (await List.ReadAsync()).Failures.ShouldNotContain(failure => failure.Stream == "ENDLESS");
    }

    [Fact]
    public async Task Older_failures_come_page_by_page_newest_first()
    {
        // A day old, so that they come after what the other tests add meanwhile. Pairs share a time.
        await fixture.Postgres.QueryAsync(
            """
            INSERT INTO "Failures" ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt")
            SELECT 'page-' || n, 'Terminated', 'PAGED', 'consumer', n, 1,
                date_trunc('day', now()) - interval '1 day' - (n / 2) * interval '1 second'
            FROM generate_series(1, 250) n
            """);

        var pages = new List<ReportedFailures> { await List.ReadAsync() };
        while (pages[^1].HasOlder)
        {
            pages.Add(await List.ReadAsync($"?before={pages[^1].Failures[^1].Id}"));
        }

        pages.SkipLast(1).ShouldAllBe(page => page.Failures.Count == 100);
        var failures = pages.SelectMany(page => page.Failures).ToList();
        failures.Select(failure => failure.Id).ShouldBeUnique();
        failures.Count(failure => failure.Stream == "PAGED").ShouldBe(250);
        failures.Select(failure => failure.AnnouncedAt).ShouldBeInOrder(SortDirection.Descending);
    }

    [Fact]
    public async Task Existing_streams_and_consumers_are_left_as_they_were()
    {
        await CreateStreamAsync("UNTOUCHED", StreamConfigRetention.Workqueue);
        await _services.PublishAsync("UNTOUCHED.a", [1]);
        await _services.PublishAsync("UNTOUCHED.b", [2]);
        var before = await DescribeAsync("UNTOUCHED");

        await _services.TerminateNextAsync("UNTOUCHED", "consumer");
        await WaitForFailureInAsync("UNTOUCHED");

        (await DescribeAsync("UNTOUCHED")).ShouldBe(before);
    }

    /// <summary>The configuration of the stream and of every consumer on it.</summary>
    private async Task<string> DescribeAsync(string name)
    {
        var stream = await _services.JetStream.GetStreamAsync(
            name, cancellationToken: TestContext.Current.CancellationToken);
        var consumers = new List<ConsumerConfig>();
        await foreach (var consumer in stream.ListConsumersAsync(TestContext.Current.CancellationToken))
        {
            consumers.Add(consumer.Info.Config);
        }

        return JsonSerializer.Serialize(new { stream.Info.Config, consumers });
    }

    private async Task CreateStreamAsync(
        string stream, StreamConfigRetention retention = StreamConfigRetention.Limits)
    {
        await _services.CreateStreamAsync(stream, retention);
        await _services.AddConsumerAsync(stream, "consumer");
    }

    /// <summary>Sends what NATS sends when a consumer terminates the stream's first message.</summary>
    private Task AnnounceAsync(string stream, string id) => AnnounceAsync(CreateAnnouncement(stream, id));

    private async Task AnnounceAsync(JsonObject announcement) => await _services.PublishAsync(
        "$JS.EVENT.ADVISORY.CONSUMER.MSG_TERMINATED.stream.consumer",
        JsonSerializer.SerializeToUtf8Bytes(announcement));

    private static JsonObject CreateAnnouncement(string stream, string id) => new()
    {
        ["type"] = "io.nats.jetstream.advisory.v1.terminated",
        ["id"] = id,
        ["timestamp"] = DateTimeOffset.UtcNow,
        ["stream"] = stream,
        ["consumer"] = "consumer",
        ["stream_seq"] = 1,
        ["deliveries"] = 1
    };

    private async Task<ReportedFailure> WaitForFailureInAsync(string stream) =>
        (await List.WaitForAsync(
            answer => answer.Failures.Any(failure => failure.Stream == stream), FailureList.TimeToAppear))
        .Failures.Where(failure => failure.Stream == stream).ShouldHaveSingleItem();

    private Task<string> QueryAsync(string stream, string column) =>
        fixture.Postgres.QueryAsync($"""SELECT {column} FROM "Failures" WHERE "Stream" = '{stream}' """);
}
