using System.Net;

using NATS.Client.Core;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Finding and reading a stream's messages. The tests share one app, so each uses a stream of its own.</summary>
public sealed class StreamMessageTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private const int PageSize = 50;

    private readonly Services _services = new(fixture.App.Nats);
    private readonly Browser _browser = new(fixture.App);

    private StreamBrowser Streams => new(_browser);

    public async ValueTask InitializeAsync() =>
        await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task Every_stream_is_listed_even_when_NATS_needs_several_answers_to_name_them()
    {
        // NATS names at most 256 at a time.
        for (var number = 0; number < 257; number++)
        {
            await _services.CreateStreamAsync($"MANY_{number}");
        }

        (await Streams.ListAsync()).Count(stream => stream.Name.StartsWith("MANY_", StringComparison.Ordinal))
            .ShouldBe(257);
    }

    /// <summary>The wanted messages are ever further apart, up to 60, because others are between them or were deleted.</summary>
    [Theory]
    [InlineData("GAPS_DELETED", null)]
    [InlineData("GAPS_BETWEEN", "GAPS_BETWEEN.wanted.>")]
    [InlineData("GAPS_WILDCARD", "*.*.b")]
    public async Task Paging_shows_every_matching_message_once_in_both_directions(string stream, string? subject)
    {
        var wanted = Enumerable.Range(1, 60).Select(gap => (long)gap * (gap + 1) / 2).ToList();
        await _services.CreateStreamAsync(stream);
        for (var sequence = 1L; sequence <= wanted[^1] + 10; sequence++)
        {
            var isWanted = wanted.Contains(sequence);
            await _services.PublishAsync($"{stream}.{(isWanted ? "wanted.b" : "other.a")}", [1]);
            if (subject is null && !isWanted)
            {
                await _services.DeleteMessageAsync(stream, sequence);
            }
        }

        var filter = subject is null ? "" : $"&subject={Uri.EscapeDataString(subject)}";
        var page = await Streams.ReadPageAsync(stream, $"?{filter}");
        page.HasNewer.ShouldBeFalse();
        var older = page.Sequences.ToList();
        while (page.HasOlder)
        {
            page = await Streams.ReadPageAsync(stream, $"?before={older[^1]}{filter}");
            page.HasNewer.ShouldBeTrue();
            older.AddRange(page.Sequences);
        }

        var newer = page.Sequences.Reverse().ToList();
        while (page.HasNewer)
        {
            page = await Streams.ReadPageAsync(stream, $"?after={newer[^1]}{filter}");
            page.HasOlder.ShouldBeTrue();
            newer.AddRange(page.Sequences.Reverse());
        }

        older.ShouldBe(wanted.AsEnumerable().Reverse());
        newer.ShouldBe(wanted);
    }

    [Fact]
    public async Task A_page_starts_with_the_newest_message_and_says_what_each_is()
    {
        await PublishAsync("NEWEST", PageSize + 1);

        var page = await Streams.ReadPageAsync("NEWEST");

        page.Stream.ShouldBe(new ReportedStreamSummary("NEWEST", PageSize + 1));
        page.Sequences.ShouldBe(Enumerable.Range(2, PageSize).Reverse().Select(sequence => (long)sequence));
        page.HasOlder.ShouldBeTrue();
        page.HasNewer.ShouldBeFalse();
        page.Target.ShouldBeNull();
        page.Messages[0].Subject.ShouldBe("NEWEST.a");
        page.Messages[0].Size.ShouldBe(3);
        page.Messages[0].StoredAt.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
    }

    /// <summary>NATS itself then finds no last message.</summary>
    [Fact]
    public async Task The_newest_messages_are_found_when_the_last_ones_were_deleted()
    {
        await PublishAsync("LAST_GONE", 5);
        await _services.DeleteMessageAsync("LAST_GONE", 5);
        await _services.DeleteMessageAsync("LAST_GONE", 4);

        var page = await Streams.ReadPageAsync("LAST_GONE");

        page.Sequences.ShouldBe([3, 2, 1]);
        page.HasNewer.ShouldBeFalse();
    }

    [Fact]
    public async Task Jumping_to_a_sequence_shows_the_messages_on_both_sides_of_it()
    {
        await PublishAsync("AROUND", 200);

        var page = await Streams.ReadPageAsync("AROUND", "?at=100");

        page.Target.ShouldBe(100);
        page.Sequences.ShouldBe(Enumerable.Range(76, PageSize).Reverse().Select(sequence => (long)sequence));
        page.HasNewer.ShouldBeTrue();
        page.HasOlder.ShouldBeTrue();
    }

    [Theory]
    [InlineData("?at=2", 4L)]
    [InlineData("?at=-5", 1L)]
    [InlineData("?at=2&subject=JUMP.b", 5L)]
    // Nothing that late, so the newest are shown.
    [InlineData("?at=6", null)]
    [InlineData("?at=9223372036854775807", null)]
    public async Task Jumping_goes_to_the_next_message_that_exists_and_matches(string query, long? target)
    {
        await _services.CreateStreamAsync("JUMP");
        foreach (var subject in new[] { "a", "a", "a", "a", "b" })
        {
            await _services.PublishAsync($"JUMP.{subject}", [1]);
        }

        await _services.DeleteMessageAsync("JUMP", 2);
        await _services.DeleteMessageAsync("JUMP", 3);

        var page = await Streams.ReadPageAsync("JUMP", query);

        page.Target.ShouldBe(target);
        page.Sequences.ShouldBe(query.Contains("subject", StringComparison.Ordinal) ? [5] : [5, 4, 1]);
    }

    [Fact]
    public async Task Jumping_to_a_time_goes_to_the_first_message_stored_then_or_later()
    {
        await PublishAsync("TIMES", 20);
        await _services.DeleteMessageAsync("TIMES", 12);
        var messages = (await Streams.ReadPageAsync("TIMES")).Messages;
        var before = messages.Single(message => message.Sequence == 11).StoredAt;
        var after = messages.Single(message => message.Sequence == 13).StoredAt;

        (await JumpAsync(after)).ShouldBe(13);
        (await JumpAsync(before.AddTicks(1))).ShouldBe(13);
        (await JumpAsync(before)).ShouldBe(11);
        (await JumpAsync(DateTimeOffset.UnixEpoch)).ShouldBe(1);
        (await JumpAsync(DateTimeOffset.UtcNow.AddDays(1))).ShouldBeNull();

        async Task<long?> JumpAsync(DateTimeOffset time) =>
            (await Streams.ReadPageAsync("TIMES", $"?time={Uri.EscapeDataString(time.ToString("O"))}")).Target;
    }

    [Theory]
    [InlineData("?subject=FILTERED.nothing")]
    [InlineData("?subject=not..a%20subject")]
    [InlineData("?before=1")]
    [InlineData("?before=-9223372036854775808")]
    [InlineData("?after=3")]
    [InlineData("?after=9223372036854775807")]
    public async Task A_page_without_messages_still_says_how_many_the_stream_holds(string query)
    {
        await PublishAsync("FILTERED", 3);

        var page = await Streams.ReadPageAsync("FILTERED", query);

        page.Messages.ShouldBeEmpty();
        page.Stream.Messages.ShouldBe(3);
    }

    [Fact]
    public async Task A_message_shows_its_headers_and_body_as_a_failure_does_and_can_be_downloaded()
    {
        await _services.CreateStreamAsync("OPENED");
        await _services.PublishAsync("OPENED.a", """{"id":1}"""u8.ToArray(), new NatsHeaders { { "Tag", "two: three" } });

        var opened = await Streams.OpenAsync("OPENED", 1);
        opened.Message.Subject.ShouldBe("OPENED.a");
        opened.Message.Sequence.ShouldBe(1);
        opened.Content.Headers.ShouldBe([new ReportedHeader("Tag", "two: three")]);
        opened.Content.Body.ShouldBe(new ReportedBody(8, "json", "{\n  \"id\": 1\n}", IsCut: false));

        var download = await Streams.AskAsync("/api/streams/OPENED/messages/1/body");
        download.Body.ShouldBe("""{"id":1}""");
        download.ContentHeaders.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/octet-stream");
        download.ContentHeaders.ContentDisposition.ShouldNotBeNull().DispositionType.ShouldBe("attachment");
    }

    [Theory]
    [InlineData("2")]
    [InlineData("2/body")]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task Opening_a_message_that_is_not_there_says_so(string path)
    {
        await PublishAsync("MISSING", 3);
        await _services.DeleteMessageAsync("MISSING", 2);

        var answer = await Streams.AskAsync($"/api/streams/MISSING/messages/{path}");

        answer.Status.ShouldBe(HttpStatusCode.NotFound);
        answer.Detail.ShouldNotBeNull().ShouldContain("no longer in the stream");
    }

    [Theory]
    [InlineData("")]
    [InlineData("/NO_SUCH_STREAM")]
    [InlineData("/NO_SUCH_STREAM/messages")]
    [InlineData("/NO_SUCH_STREAM/messages/1")]
    [InlineData("/NO_SUCH_STREAM/messages/1/body")]
    public async Task Reading_streams_needs_a_session(string path)
    {
        using var stranger = new Browser(fixture.App);

        (await stranger.SendAsync(HttpMethod.Get, $"/api/streams{path}")).Status.ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>NATS reads a name as part of a subject, so some would mean something else to it.</summary>
    [Theory]
    [InlineData("REDELIVER_FAILURES")]
    [InlineData("REDELIVER_FAILURES%20")]
    [InlineData("REDELIVER_FAILURES%0D%0A")]
    [InlineData("%20")]
    [InlineData("*")]
    [InlineData("%3E")]
    [InlineData("a.b")]
    [InlineData("NO_SUCH_STREAM")]
    public async Task A_stream_that_is_Redelivers_own_or_not_there_cannot_be_opened(string stream)
    {
        foreach (var path in new[] { "", "/messages", "/messages/1", "/messages/1/body" })
        {
            var answer = await Streams.AskAsync($"/api/streams/{stream}{path}");

            answer.Status.ShouldBe(HttpStatusCode.NotFound, path);
            answer.Detail.ShouldNotBeNull().ShouldContain("There is no stream");
        }
    }

    private async Task PublishAsync(string stream, int count)
    {
        await _services.CreateStreamAsync(stream);
        for (var message = 0; message < count; message++)
        {
            await _services.PublishAsync($"{stream}.a", [1, 2, 3]);
        }
    }
}
