using System.Net;
using System.Text;
using System.Text.Json;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What opening a failure shows. The tests share one app, so each uses a stream of its own.</summary>
public sealed class FailureDetailsTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private const int Megabyte = 1024 * 1024;

    private static readonly string[] Tags = ["one", "two: three"];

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

    [Fact]
    public async Task Shows_the_failure_and_every_header_including_repeated_ones()
    {
        var opened = await CaptureAsync("HEADERS", "hello"u8.ToArray(), new NatsHeaders { { "Tag", Tags }, { "Empty", "" } });

        opened.Failure.Stream.ShouldBe("HEADERS");
        opened.Failure.Consumer.ShouldBe("consumer");
        opened.Failure.Subject.ShouldBe("HEADERS.a");
        opened.Failure.Reason.ShouldBe("broken");
        opened.Failure.Status.ShouldBe("open");
        opened.Message.ShouldNotBeNull().Headers.ShouldBe(
            [new("Tag", "one"), new("Tag", "two: three"), new("Empty", "")], ignoreOrder: true);
    }

    [Fact]
    public async Task A_JSON_body_is_formatted_without_changing_its_values()
    {
        // JavaScript would round this number.
        var body = await CaptureBodyAsync("JSON", """{"id":12345678901234567890,"price":1.10,"name":"Zoë <b>"}""");

        body.Format.ShouldBe("json");
        body.Text.ShouldBe(
            """
            {
              "id": 12345678901234567890,
              "price": 1.10,
              "name": "Zoë <b>"
            }
            """);
    }

    [Theory]
    [InlineData("TEXT_PLAIN", "Zoë said:\r\n\t{not JSON}")]
    [InlineData("TEXT_HTML", "<script>alert(1)</script>")]
    [InlineData("TEXT_EMPTY", "")]
    // Valid by its grammar, but half a character can't be read as text.
    [InlineData("TEXT_HALF", """{"a":"\ud800"}""")]
    public async Task Other_text_is_shown_as_it_is(string stream, string text)
    {
        var body = await CaptureBodyAsync(stream, text);

        body.Format.ShouldBe("text");
        body.Text.ShouldBe(text);
        body.IsCut.ShouldBeFalse();
    }

    [Theory]
    [InlineData("BINARY_INVALID", new byte[] { 0xff, 0x00, 0x41 }, "ff 00 41")]
    // Every byte is valid text, but it isn't meant to be read.
    [InlineData("BINARY_CONTROL", new byte[] { 0x0a, 0x03, 0x41 }, "0a 03 41")]
    [InlineData(
        "BINARY_LINES",
        new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 },
        "00 01 02 03 04 05 06 07 08 09 0a 0b 0c 0d 0e 0f\n10")]
    public async Task Binary_content_is_shown_as_hex_with_its_size(string stream, byte[] content, string hex)
    {
        var body = (await CaptureAsync(stream, content)).Message.ShouldNotBeNull().Body;

        body.Format.ShouldBe("binary");
        body.Text.ShouldBe(hex);
        body.Size.ShouldBe(content.Length);
    }

    /// <summary>Stored directly, because the NATS servers in the tests accept at most 1 MB.</summary>
    [Fact]
    public async Task A_body_over_1_MB_shows_the_first_1_MB_and_can_be_downloaded_in_full()
    {
        // The last character that fits starts inside the first 1 MB and ends outside it.
        var id = await InsertAsync("LARGE", $"convert_to(repeat('a', {Megabyte - 1}) || 'é' || repeat('z', 10), 'UTF8')");

        var body = (await OpenAsync(id)).Message.ShouldNotBeNull().Body;
        body.IsCut.ShouldBeTrue();
        body.Size.ShouldBe(Megabyte + 11);
        body.Format.ShouldBe("text");
        body.Text.ShouldBe(new string('a', Megabyte - 1));

        (await DownloadAsync(id)).Body.ShouldBe($"{new string('a', Megabyte - 1)}é{new string('z', 10)}");
    }

    [Fact]
    public async Task A_body_of_exactly_1_MB_is_shown_whole()
    {
        var id = await InsertAsync("EXACT", $"convert_to(repeat('a', {Megabyte}), 'UTF8')");

        var body = (await OpenAsync(id)).Message.ShouldNotBeNull().Body;

        body.IsCut.ShouldBeFalse();
        body.Text.Length.ShouldBe(Megabyte);
    }

    [Fact]
    public async Task A_downloaded_body_is_saved_and_never_opened_as_a_page()
    {
        var opened = await CaptureAsync("DOWNLOADED", "<script>alert(1)</script>"u8.ToArray());

        var download = await DownloadAsync(opened.Failure.Id);

        download.Body.ShouldBe("<script>alert(1)</script>");
        download.ContentHeaders.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/octet-stream");
        download.ContentHeaders.ContentDisposition.ShouldNotBeNull().DispositionType.ShouldBe("attachment");
    }

    [Fact]
    public async Task A_message_that_is_no_longer_available_has_no_content_to_show_or_download()
    {
        await _services.CreateStreamAsync("GONE", StreamConfigRetention.Workqueue);
        var opened = await CaptureInAsync("GONE", [1]);

        opened.Failure.IsMessageAvailable.ShouldBeFalse();
        opened.Message.ShouldBeNull();
        var download = await _browser.SendAsync(HttpMethod.Get, $"/api/failures/{opened.Failure.Id}/body");
        download.Status.ShouldBe(HttpStatusCode.NotFound);
        download.Detail.ShouldNotBeNull().ShouldContain("no longer available");
    }

    [Theory]
    [InlineData("")]
    [InlineData("/body")]
    public async Task A_failure_that_is_not_kept_any_more_cannot_be_opened(string path)
    {
        var expired = await InsertAsync("EXPIRED", "'a'", age: "31 days");

        foreach (var id in new[] { expired, long.MaxValue })
        {
            var answer = await _browser.SendAsync(HttpMethod.Get, $"/api/failures/{id}{path}");
            answer.Status.ShouldBe(HttpStatusCode.NotFound);
            answer.Detail.ShouldNotBeNullOrEmpty();
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("/body")]
    public async Task Opening_a_failure_needs_a_session(string path)
    {
        using var stranger = new Browser(fixture.App);

        (await stranger.SendAsync(HttpMethod.Get, $"/api/failures/1{path}")).Status
            .ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_address_of_a_failure_opens_the_page()
    {
        using var stranger = new Browser(fixture.App);

        var page = await stranger.SendAsync(HttpMethod.Get, "/failures/7?stream=ORDERS");

        page.Status.ShouldBe(HttpStatusCode.OK);
        page.Body.ShouldContain("<app-root");
    }

    private async Task<ReportedBody> CaptureBodyAsync(string stream, string text) =>
        (await CaptureAsync(stream, Encoding.UTF8.GetBytes(text))).Message.ShouldNotBeNull().Body;

    private async Task<OpenedFailure> CaptureAsync(string stream, byte[] body, NatsHeaders? headers = null)
    {
        await _services.CreateStreamAsync(stream);
        return await CaptureInAsync(stream, body, headers);
    }

    /// <summary>Sends a message that a consumer terminates, and opens the failure.</summary>
    private async Task<OpenedFailure> CaptureInAsync(string stream, byte[] body, NatsHeaders? headers = null)
    {
        await _services.AddConsumerAsync(stream, "consumer");
        await _services.PublishAsync($"{stream}.a", body, headers);
        await _services.TerminateNextAsync(stream, "consumer", "broken");
        var list = await List.WaitForAsync(
            answer => answer.Failures.Any(failure => failure.Stream == stream), FailureList.TimeToAppear);
        return await OpenAsync(list.Failures.Single(failure => failure.Stream == stream).Id);
    }

    private async Task<long> InsertAsync(string stream, string body, string age = "0 days") =>
        long.Parse(
            (await fixture.Postgres.QueryAsync(
                $"""
                INSERT INTO "Failures"
                    ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Subject", "Body")
                VALUES (gen_random_uuid(), 'Terminated', '{stream}', 'consumer', 1, 1, now() - interval '{age}', '{stream}.a', {body})
                RETURNING "Id"
                """)).Split('\n')[0],
            System.Globalization.CultureInfo.InvariantCulture);

    private async Task<OpenedFailure> OpenAsync(long id)
    {
        var answer = await _browser.SendAsync(HttpMethod.Get, $"/api/failures/{id}");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<OpenedFailure>(answer.Body, JsonSerializerOptions.Web)!;
    }

    private async Task<Answer> DownloadAsync(long id)
    {
        var answer = await _browser.SendAsync(HttpMethod.Get, $"/api/failures/{id}/body");
        answer.Status.ShouldBe(HttpStatusCode.OK);
        return answer;
    }
}
