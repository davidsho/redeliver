using System.Net;
using System.Text;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What replaying a failure sends, and when it is refused. The tests share one app, so each uses a stream of its own.</summary>
public sealed class ReplayTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private readonly Services _services = new(fixture.App.Nats);
    private readonly Browser _browser = new(fixture.App);

    private FailureList List => new(_browser);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await SignInAsAsync(_browser, "operator", "Operator");

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task Sends_the_same_body_to_the_same_subject_and_says_where_it_was_stored()
    {
        await _services.CreateStreamAsync("SAME");
        await _services.PublishAsync("SAME.other", [1]);
        var id = await fixture.AddFailureAsync("SAME", "SAME.a", """decode('ff00410d0a', 'hex')""");

        var answer = await List.ReplayAsync(id);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Read("stream").ShouldBe("SAME");
        answer.Read("sequence").ShouldBe("2");
        answer.Read("isRecorded").ShouldBe("True");
        var stored = (await _services.ReadAllAsync("SAME"))[^1];
        stored.Subject.ShouldBe("SAME.a");
        stored.Data.ToArray().ShouldBe([0xff, 0x00, 0x41, 0x0d, 0x0a]);
        stored.Hdrs.ShouldBeNullOrEmpty();
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("replayed");
        (await ReadAuditAsync(id)).ShouldBe("operator|Replay|SAME.a|Succeeded|Stored in SAME at sequence 2");
    }

    [Fact]
    public async Task Renames_only_headers_that_start_with_Nats_and_keeps_every_other_byte()
    {
        await _services.CreateStreamAsync("HEADERS");
        var id = await AddWithHeadersAsync(
            "HEADERS", "Tag: one", "Tag: two", "tag: other case", "Name: Zoë", "Spaces:   a  ", "Empty: ",
            "nats-lower: kept", "X-Nats-Msg-Id: kept", "Nats-Expected-Stream: ELSEWHERE", "Nats-Many: 1", "Nats-Many: 2");

        (await List.ReplayAsync(id)).Status.ShouldBe(HttpStatusCode.OK);

        (await ReadHeadersAsync("HEADERS")).ShouldBe(
        [
            "Tag: one", "Tag: two", "tag: other case", "Name: Zoë", "Spaces:   a  ", "Empty: ",
            "nats-lower: kept", "X-Nats-Msg-Id: kept", "Original-Nats-Expected-Stream: ELSEWHERE",
            "Original-Nats-Many: 1", "Original-Nats-Many: 2"
        ]);
    }

    [Fact]
    public async Task A_header_value_that_is_not_UTF8_keeps_its_bytes()
    {
        await _services.CreateStreamAsync("LATIN");
        // An é as one byte, which on its own isn't valid UTF-8.
        var headers = Encoding.Latin1.GetBytes("NATS/1.0\r\nName: Andr\u00e9\r\n\r\n");
        var id = await fixture.AddFailureAsync("LATIN", "LATIN.a", headers: headers);

        (await List.ReplayAsync(id)).Status.ShouldBe(HttpStatusCode.OK);

        Convert.FromBase64String((await _services.ReadAllAsync("LATIN"))[^1].Hdrs!).ShouldBe(headers);
    }

    [Theory]
    [InlineData("FIRST", "Nats-Msg-Id: second", "Original-Nats-Msg-Id: first")]
    [InlineData("LAST", "Original-Nats-Msg-Id: first", "Nats-Msg-Id: second")]
    public async Task An_original_header_from_an_earlier_replay_keeps_its_value(string stream, params string[] headers)
    {
        await _services.CreateStreamAsync(stream);
        var id = await AddWithHeadersAsync(stream, headers);

        (await List.ReplayAsync(id)).Status.ShouldBe(HttpStatusCode.OK);

        (await ReadHeadersAsync(stream)).ShouldBe(["Original-Nats-Msg-Id: first"]);
    }

    [Theory]
    [InlineData("Bad name: value")]
    [InlineData("no colon")]
    [InlineData(": no name")]
    public async Task A_header_that_cannot_be_sent_unchanged_is_an_error_and_nothing_is_sent(string header)
    {
        await _services.CreateStreamAsync("MALFORMED");
        var id = await AddWithHeadersAsync("MALFORMED", header);

        await AssertNotSentAsync(id, HttpStatusCode.UnprocessableEntity, "header", "Failed");

        (await _services.ReadAllAsync("MALFORMED")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_message_with_an_ID_is_stored_again_within_the_duplicate_window()
    {
        await _services.CreateStreamAsync("TWICE");
        var headers = new NatsHeaders { ["Nats-Msg-Id"] = "order-1" };
        await _services.PublishAsync("TWICE.a", [1], headers);
        var id = await AddWithHeadersAsync("TWICE", "Nats-Msg-Id: order-1");

        (await List.ReplayAsync(id)).Read("sequence").ShouldBe("2");

        (await _services.ReadAllAsync("TWICE")).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_message_that_was_a_rollup_removes_nothing()
    {
        await _services.CreateStreamAsync(new StreamConfig("ROLLUP", ["ROLLUP.>"]) { AllowRollupHdrs = true });
        await _services.PublishAsync("ROLLUP.a", [1]);
        await _services.PublishAsync("ROLLUP.b", [1]);
        var id = await AddWithHeadersAsync("ROLLUP", "Nats-Rollup: all");

        (await List.ReplayAsync(id)).Status.ShouldBe(HttpStatusCode.OK);

        (await _services.ReadAllAsync("ROLLUP")).Count.ShouldBe(3);
    }

    [Fact]
    public async Task Without_a_stream_for_the_subject_nothing_is_sent()
    {
        var id = await fixture.AddFailureAsync("REMOVED", "REMOVED.a");

        await AssertNotSentAsync(id, HttpStatusCode.UnprocessableEntity, "No stream stores", "Failed");
    }

    [Fact]
    public async Task The_reason_is_shown_when_JetStream_refuses_the_message()
    {
        await _services.CreateStreamAsync(new StreamConfig("SMALL", ["SMALL.>"]) { MaxMsgSize = 10 });
        var id = await fixture.AddFailureAsync("SMALL", "SMALL.a", "repeat('a', 100)::bytea");

        await AssertNotSentAsync(id, HttpStatusCode.UnprocessableEntity, "message size exceeds maximum allowed", "Failed");
    }

    /// <summary>The new names are longer, so a message that NATS accepted before can be too large now.</summary>
    [Fact]
    public async Task A_message_over_the_limit_of_NATS_is_an_error_and_the_connection_survives()
    {
        await _services.CreateStreamAsync("LARGE");
        var id = await fixture.AddFailureAsync(
            "LARGE", "LARGE.a", $"repeat('a', {1024 * 1024 - 35})::bytea", headers: Raw("Nats-Msg-Id: 1"));

        await AssertNotSentAsync(id, HttpStatusCode.UnprocessableEntity, "too large", "Failed");

        (await List.ReplayAsync(await fixture.AddFailureAsync("LARGE", "LARGE.a"))).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_failure_whose_message_is_gone_cannot_be_replayed()
    {
        var id = await fixture.AddFailureAsync("GONE", "GONE.a");
        await fixture.Postgres.QueryAsync($"""UPDATE "Failures" SET "Subject" = NULL, "Body" = NULL WHERE "Id" = {id}""");

        var answer = await List.ReplayAsync(id);

        answer.Status.ShouldBe(HttpStatusCode.NotFound);
        answer.Detail.ShouldNotBeNull().ShouldContain("no longer available");
    }

    [Theory]
    [InlineData("$KV.settings.a")]
    [InlineData("$JS.API.STREAM.DELETE.PROTECTED")]
    [InlineData("_INBOX.a")]
    public async Task Subjects_with_a_meaning_to_NATS_are_refused(string subject)
    {
        await _services.CreateStreamAsync("PROTECTED");
        await _services.CreateStreamAsync(new StreamConfig("KV_settings", ["$KV.settings.>"]));
        await using var listener = await _services.JetStream.Connection.SubscribeCoreAsync<byte[]>(subject, cancellationToken: Cancellation);
        await _services.JetStream.Connection.PingAsync(Cancellation);

        await AssertNotSentAsync(
            await fixture.AddFailureAsync("PROTECTED", subject), HttpStatusCode.Forbidden, subject, "Refused");

        await _services.JetStream.Connection.PingAsync(Cancellation);
        listener.Msgs.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Requests_at_the_same_moment_send_one_message()
    {
        await _services.CreateStreamAsync("ONCE");
        var id = await fixture.AddFailureAsync("ONCE", "ONCE.a");
        using var other = new Browser(fixture.App);
        await SignInAsAsync(other, "second-operator", "Operator");

        var answers = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(number => new FailureList(number % 2 == 0 ? _browser : other).ReplayAsync(id, 0)));

        answers.Select(answer => answer.Status).Order().ShouldBe(
            [HttpStatusCode.OK, .. Enumerable.Repeat(HttpStatusCode.Conflict, 9)]);
        (await _services.ReadAllAsync("ONCE")).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("AGAIN_REPLAYED", "Replayed")]
    [InlineData("AGAIN_DISCARDED", "Discarded")]
    public async Task A_failure_that_was_dealt_with_can_be_replayed_by_someone_who_has_seen_that(string stream, string status)
    {
        await _services.CreateStreamAsync(stream);
        var id = await fixture.AddFailureAsync(stream, $"{stream}.a");
        await fixture.Postgres.QueryAsync(
            $"""UPDATE "Failures" SET "Status" = '{status}', "Version" = 1 WHERE "Id" = {id}""");

        var unaware = await List.ReplayAsync(id, version: 0);
        unaware.Status.ShouldBe(HttpStatusCode.Conflict);
        unaware.Detail.ShouldNotBeNull().ShouldContain("Nothing was sent");
        (await _services.ReadAllAsync(stream)).ShouldBeEmpty();

        (await List.ReplayAsync(id)).Status.ShouldBe(HttpStatusCode.OK);
        (await _services.ReadAllAsync(stream)).ShouldHaveSingleItem();
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("replayed");
    }

    [Fact]
    public async Task A_Viewer_and_someone_without_a_session_are_refused()
    {
        await _services.CreateStreamAsync("ROLES");
        var id = await fixture.AddFailureAsync("ROLES", "ROLES.a");
        using var viewer = new Browser(fixture.App);
        await SignInAsAsync(viewer, "viewer", "Viewer");
        using var stranger = new Browser(fixture.App);

        (await new FailureList(viewer).ReplayAsync(id)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await new FailureList(stranger).ReplayAsync(id, 0)).Status.ShouldBe(HttpStatusCode.Unauthorized);

        (await _services.ReadAllAsync("ROLES")).ShouldBeEmpty();
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");
    }

    private static byte[] Raw(params string[] headers) =>
        Encoding.UTF8.GetBytes($"NATS/1.0\r\n{string.Concat(headers.Select(header => $"{header}\r\n"))}\r\n");

    private async Task SignInAsAsync(Browser browser, string username, string role)
    {
        if (await fixture.Postgres.QueryAsync($"""SELECT count(*) FROM "Users" WHERE "Username" = '{username}'""") == "0")
        {
            await fixture.AddUserAsync(username, role);
        }

        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    private Task<long> AddWithHeadersAsync(string stream, params string[] headers) =>
        fixture.AddFailureAsync(stream, $"{stream}.a", headers: Raw(headers));

    /// <summary>Reads the last message's headers as NATS stored them.</summary>
    private async Task<string[]> ReadHeadersAsync(string stream) =>
        Encoding.UTF8.GetString(Convert.FromBase64String((await _services.ReadAllAsync(stream))[^1].Hdrs!))
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[1..];

    private async Task AssertNotSentAsync(long id, HttpStatusCode status, string reason, string result)
    {
        var answer = await List.ReplayAsync(id);

        answer.Status.ShouldBe(status, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain(reason);
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");
        var audit = await ReadAuditAsync(id);
        audit.ShouldContain($"|{result}|");
        audit.ShouldContain(reason);
    }

    private Task<string> ReadAuditAsync(long id) =>
        fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "Username", "Action", "Subject", "Result", "Detail")
            FROM "AuditEntries" WHERE "FailureId" = {id}
            """);
}
