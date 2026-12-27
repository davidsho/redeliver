using System.Net;
using System.Text;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// What an edited copy sends, and when it is refused. The tests share one app, so each uses a stream of its own, which
/// stores the subjects that start with "edit." and its name.
/// </summary>
public sealed class EditedCopyTests(AppThatAllowsSending fixture) : IClassFixture<AppThatAllowsSending>, IAsyncLifetime
{
    private const int Megabyte = 1024 * 1024;

    private static readonly object[] NoHeaders = [];
    private static readonly byte[] Binary = [0xff, 0x00, 0x41, 0x0d, 0x0a];

    private readonly Services _services = new(
        NatsOpts.Default with { Url = fixture.App.Nats.Url, HeaderEncoding = Encoding.UTF8 });
    private readonly Browser _browser = new(fixture.App);

    private FailureList List => new(_browser);

    private EditForm Form => new(_browser);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await SignInAsAsync(_browser, "publisher", "Publisher");

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task The_form_holds_the_subject_headers_and_body_of_a_failure_or_any_message()
    {
        await CreateStreamAsync("form");
        var headers = Raw("Tag: one", "Tag: two", "Nats-Msg-Id: 7", "Name: Zoë", "Spaces:   a ");
        var id = await fixture.AddFailureAsync("form", "edit.form.a", """convert_to('{"a": 1.0}', 'UTF8')""", headers: headers);
        // The client sends the same bytes.
        await _services.PublishAsync("edit.form.a", """{"a": 1.0}"""u8.ToArray(), new NatsHeaders
        {
            ["Tag"] = new(["one", "two"]),
            ["Nats-Msg-Id"] = "7",
            ["Name"] = "Zoë",
            ["Spaces"] = "  a "
        });

        foreach (var original in new[] { EditForm.OfFailure(id), EditForm.OfMessage("form", 1) })
        {
            var draft = await Form.StartAsync(original);

            draft.Subject.ShouldBe("edit.form.a");
            draft.Headers.Select(header => $"{header.Name}:{header.Value}|").ShouldBe(
                ["Tag:one|", "Tag:two|", "Original-Nats-Msg-Id:7|", "Name:Zoë|", "Spaces:  a |"]);
            draft.Body.ShouldBe(new ReportedDraftBody(10, """{"a": 1.0}"""));
            draft.AllowedSubjects.ShouldContain("edit.*.a");
        }
    }

    [Fact]
    public async Task Sends_the_edited_message_and_says_where_it_was_stored()
    {
        await CreateStreamAsync("all");
        var id = await fixture.AddFailureAsync("all", "elsewhere.a", headers: Raw("Keep: 1", "Change: 1", "Remove: 1", "Nats-Msg-Id: 7"));

        var answer = await Form.SendFromFailureAsync(id, new
        {
            subject = "edit.all.a",
            headers = new object[]
            {
                new { original = 0 }, new { original = 1, value = "Zoë: 2" }, new { original = 3 }, new { name = "New", value = "" }
            },
            body = "é\r\n{"
        });

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Read("stream").ShouldBe("all");
        answer.Read("sequence").ShouldBe("1");
        answer.Read("isRecorded").ShouldBe("True");
        var stored = (await _services.ReadAllAsync("all")).ShouldHaveSingleItem();
        stored.Subject.ShouldBe("edit.all.a");
        ReadHeaders(stored).ShouldBe(Raw("Keep: 1", "Change: Zoë: 2", "Original-Nats-Msg-Id: 7", "New: "));
        Encoding.UTF8.GetString(stored.Data.Span).ShouldBe("é\r\n{");
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("replayed");
        (await ReadAuditAsync(id)).ShouldBe($"publisher|SendEditedCopy|{id}|edit.all.a|Succeeded|Stored in all at sequence 1");
    }

    [Fact]
    public async Task What_the_user_leaves_alone_is_sent_byte_for_byte()
    {
        await CreateStreamAsync("bytes");
        // An é as one byte, which on its own isn't valid UTF-8.
        var headers = Encoding.Latin1.GetBytes("NATS/1.0\r\nName: Andr\u00e9\r\nOther: Andr\u00e9 \r\n\r\n");
        var id = await fixture.AddFailureAsync("bytes", "edit.bytes.a", "decode('ff00410d0a', 'hex')", headers: headers);

        var answer = await Form.SendFromFailureAsync(
            id,
            new { subject = "edit.bytes.a", headers = new object[] { new { original = 0 }, new { original = 1, name = "Renamed" } } });

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        var stored = (await _services.ReadAllAsync("bytes"))[^1];
        stored.Data.ToArray().ShouldBe(Binary);
        Convert.FromBase64String(stored.Hdrs!).ShouldBe(
            Encoding.Latin1.GetBytes("NATS/1.0\r\nName: Andr\u00e9\r\nRenamed: Andr\u00e9 \r\n\r\n"));
    }

    [Theory]
    [InlineData("large", "repeat('a', 1024 * 1024 + 1)::bytea")]
    [InlineData("binary", "decode('ff00410d0a', 'hex')")]
    public async Task A_body_that_cannot_be_edited_can_only_be_sent_as_it_is(string stream, string body)
    {
        await CreateStreamAsync(stream);
        var id = await fixture.AddFailureAsync(stream, $"edit.{stream}.a", body);

        (await Form.StartAsync(EditForm.OfFailure(id))).Body.Text.ShouldBeNull();
        var answer = await Form.SendFromFailureAsync(id, new { subject = $"edit.{stream}.a", headers = NoHeaders, body = "new" });

        answer.Status.ShouldBe(HttpStatusCode.BadRequest);
        answer.Detail.ShouldNotBeNull().ShouldContain("can't be edited");
        await AssertNothingSentAsync(stream, id);
    }

    [Fact]
    public async Task A_body_of_exactly_1_MB_can_be_edited()
    {
        var id = await fixture.AddFailureAsync("edge", "edit.edge.a", $"repeat('a', {Megabyte})::bytea");

        (await Form.StartAsync(EditForm.OfFailure(id))).Body.Text.ShouldNotBeNull().Length.ShouldBe(Megabyte);
    }

    [Theory]
    [InlineData("edit.é")]
    [InlineData("edit.wide.b.c")]
    public async Task A_subject_that_matches_the_list_is_allowed(string subject)
    {
        await _services.CreateStreamAsync(new StreamConfig("ALLOWED", ["edit.é", "edit.wide.b.>"]));
        await _services.PublishAsync("edit.é", [1]);

        var answer = await Form.SendFromStreamAsync("ALLOWED", 1, new { subject, headers = NoHeaders });

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        (await _services.ReadAllAsync("ALLOWED"))[^1].Subject.ShouldBe(subject);
        await _services.DeleteStreamIfAnyAsync("ALLOWED");
    }

    [Theory]
    [InlineData("edit.refused", "ALLOWED_SUBJECTS doesn't allow")]
    [InlineData("edit.refused.a.b", "ALLOWED_SUBJECTS doesn't allow")]
    [InlineData("EDIT.refused.a", "ALLOWED_SUBJECTS doesn't allow")]
    [InlineData("$KV.settings.a", "NATS uses")]
    [InlineData("$JS.API.STREAM.DELETE.refused", "NATS uses")]
    [InlineData("_INBOX.a", "NATS uses")]
    public async Task Other_subjects_and_those_with_a_meaning_to_NATS_are_refused_and_recorded(string subject, string reason)
    {
        await CreateStreamAsync("refused");
        var id = await fixture.AddFailureAsync("refused", "edit.refused.a");

        var answer = await Form.SendFromFailureAsync(id, new { subject, headers = NoHeaders });
        var preview = await Form.FindReceiversAsync(subject);

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain(reason);
        preview.Status.ShouldBe(HttpStatusCode.Forbidden);
        preview.Detail.ShouldBe(answer.Detail);
        await AssertNothingSentAsync("refused", id);
        (await ReadAuditAsync(id)).ShouldStartWith($"publisher|SendEditedCopy|{id}|{subject}|Refused|");
    }

    [Theory]
    [InlineData("")]
    [InlineData("edit.*.a")]
    [InlineData("edit.wide.>")]
    [InlineData("edit.wide.a*")]
    [InlineData("edit.wide..a")]
    [InlineData("edit.wide.a.")]
    [InlineData("edit.wide.a b")]
    [InlineData("edit.wide.a\r\nPUB x 0")]
    [InlineData("edit.wide.a\0")]
    public async Task Wildcards_and_subjects_that_are_not_valid_are_refused(string subject)
    {
        await CreateStreamAsync("invalid");
        var id = await fixture.AddFailureAsync("invalid", "edit.invalid.a");

        var answer = await Form.SendFromFailureAsync(id, new { subject, headers = NoHeaders });

        answer.Status.ShouldBe(HttpStatusCode.BadRequest, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("subject");
        (await Form.FindReceiversAsync(subject)).Status.ShouldBe(HttpStatusCode.BadRequest);
        await AssertNothingSentAsync("invalid", id);
    }

    [Fact]
    public async Task A_subject_longer_than_NATS_accepts_is_refused_before_it_costs_the_connection()
    {
        var id = await fixture.AddFailureAsync("long", "edit.long.a");

        (await Form.SendFromFailureAsync(id, new { subject = $"edit.wide.{new string('a', 5000)}", headers = NoHeaders }))
            .Status.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("Nats-Msg-Id", "1", "NATS acts on headers")]
    [InlineData("Bad name", "1", "Bad name")]
    [InlineData("Bad:name", "1", "Bad:name")]
    [InlineData("", "1", "name of a header")]
    [InlineData("Zoë", "1", "Zoë")]
    [InlineData("Good", "1\r\nNats-Rollup: all", "line end")]
    [InlineData("Good", "1\n", "line end")]
    public async Task A_header_that_must_not_be_sent_is_refused_with_the_reason(string name, string value, string reason)
    {
        await CreateStreamAsync("headers");
        var id = await fixture.AddFailureAsync("headers", "edit.headers.a", headers: Raw("Tag: 1"));

        object[] edits = [new { name, value }, new { original = 0, name, value }];
        foreach (var edit in edits)
        {
            var answer = await Form.SendFromFailureAsync(id, new { subject = "edit.headers.a", headers = new[] { edit } });

            answer.Status.ShouldBe(HttpStatusCode.BadRequest, answer.Body);
            answer.Detail.ShouldNotBeNull().ShouldContain(reason);
        }

        await AssertNothingSentAsync("headers", id);
    }

    [Fact]
    public async Task A_header_whose_value_must_not_be_sent_is_named_even_if_its_name_was_not_changed()
    {
        var id = await fixture.AddFailureAsync("named", "edit.named.a", headers: Raw("Other: 1", "Tag: 1"));

        var answer = await Form.SendFromFailureAsync(
            id, new { subject = "edit.named.a", headers = new object[] { new { original = 1, value = "1\n" } } });

        answer.Status.ShouldBe(HttpStatusCode.BadRequest, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("\"Tag\"");
    }

    [Fact]
    public async Task A_header_that_is_not_in_the_original_is_refused()
    {
        var id = await fixture.AddFailureAsync("unknown", "edit.unknown.a", headers: Raw("Tag: 1"));

        foreach (var edit in new object?[] { null, new { original = 1 }, new { original = -1 }, new { name = "New" }, new { } })
        {
            (await Form.SendFromFailureAsync(id, new { subject = "edit.unknown.a", headers = new[] { edit } }))
                .Status.ShouldBe(HttpStatusCode.BadRequest);
        }
    }

    /// <summary>A replay can't send such a message at all.</summary>
    [Fact]
    public async Task A_malformed_header_can_be_corrected_or_removed()
    {
        await CreateStreamAsync("malformed");
        var id = await fixture.AddFailureAsync("malformed", "edit.malformed.a", headers: Raw("no colon", "Bad name: 1"));

        var untouched = await Form.SendFromFailureAsync(
            id, new { subject = "edit.malformed.a", headers = new object[] { new { original = 0 } } });
        var corrected = await Form.SendFromFailureAsync(
            id, new { subject = "edit.malformed.a", headers = new object[] { new { original = 0, name = "No-Colon" } } }, version: 1);

        untouched.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        corrected.Status.ShouldBe(HttpStatusCode.OK, corrected.Body);
        ReadHeaders((await _services.ReadAllAsync("malformed")).ShouldHaveSingleItem()).ShouldBe(Raw("No-Colon: "));
    }

    [Fact]
    public async Task Without_a_stream_for_the_subject_nothing_is_sent_to_someone_who_did_not_accept_that()
    {
        var id = await fixture.AddFailureAsync("any", "unstored.a");
        await using var listener = await _services.JetStream.Connection.SubscribeCoreAsync<byte[]>(
            "unstored.a", cancellationToken: Cancellation);
        await _services.JetStream.Connection.PingAsync(Cancellation);

        var answer = await Form.SendFromFailureAsync(id, new { subject = "unstored.a", headers = NoHeaders });

        answer.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        answer.Detail.ShouldNotBeNull().ShouldContain("No stream stores");
        await _services.JetStream.Connection.PingAsync(Cancellation);
        listener.Msgs.TryRead(out _).ShouldBeFalse();
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");
        (await ReadAuditAsync(id)).ShouldContain("|Failed|No stream stores");
    }

    [Fact]
    public async Task The_reason_is_shown_when_JetStream_refuses_the_message()
    {
        await _services.CreateStreamAsync(new StreamConfig("small", ["edit.small.>"]) { MaxMsgSize = 10 });
        var id = await fixture.AddFailureAsync("small", "edit.small.a");

        var answer = await Form.SendFromFailureAsync(
            id, new { subject = "edit.small.a", headers = NoHeaders, body = new string('a', 100) });

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.Detail.ShouldNotBeNull().ShouldContain("message size exceeds maximum allowed");
        await AssertNothingSentAsync("small", id);
    }

    [Fact]
    public async Task If_someone_changed_the_failure_first_nothing_is_sent()
    {
        await CreateStreamAsync("changed");
        var id = await fixture.AddFailureAsync("changed", "edit.changed.a");
        (await List.DiscardAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);

        var answer = await Form.SendFromFailureAsync(id, new { subject = "edit.changed.a", headers = NoHeaders });

        answer.Status.ShouldBe(HttpStatusCode.Conflict);
        answer.Detail.ShouldNotBeNull().ShouldContain("Nothing was sent");
        (await _services.ReadAllAsync("changed")).ShouldBeEmpty();
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("discarded");
    }

    [Fact]
    public async Task Requests_at_the_same_moment_send_one_message()
    {
        await CreateStreamAsync("once");
        var id = await fixture.AddFailureAsync("once", "edit.once.a");

        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(number => number % 2 == 0
            ? List.ReplayAsync(id, 0)
            : Form.SendFromFailureAsync(id, new { subject = "edit.once.a", headers = NoHeaders })));

        answers.Select(answer => answer.Status).Order().ShouldBe(
            [HttpStatusCode.OK, .. Enumerable.Repeat(HttpStatusCode.Conflict, 9)]);
        (await _services.ReadAllAsync("once")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_copy_of_a_stream_message_is_recorded_with_its_stream_and_sequence_but_not_its_body()
    {
        await CreateStreamAsync("browsed");
        await _services.PublishAsync("edit.browsed.b", [1]);
        await _services.PublishAsync("edit.browsed.b", "b"u8.ToArray());

        var answer = await Form.SendFromStreamAsync(
            "browsed", 2, new { subject = "edit.browsed.a", headers = NoHeaders, body = "a secret" });

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Read("sequence").ShouldBe("3");
        using var admin = new Browser(fixture.App);
        (await admin.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        var entry = (await new AuditLog(admin).ReadAsync("?action=sendEditedCopy")).Entries
            .Single(entry => entry.OriginalStream == "browsed");
        entry.Username.ShouldBe("publisher");
        entry.OriginalSequence.ShouldBe(2);
        entry.FailureId.ShouldBeNull();
        entry.Subject.ShouldBe("edit.browsed.a");
        entry.Result.ShouldBe("succeeded");
        entry.Detail.ShouldBe("Stored in browsed at sequence 3");
        (await fixture.Postgres.QueryAsync("""SELECT string_agg(entry::text, ' ') FROM "AuditEntries" entry"""))
            .ShouldNotContain("secret");
    }

    /// <summary>The new stream's message has the same sequence, and its body would be sent as the part left alone.</summary>
    [Fact]
    public async Task If_the_stream_holds_another_message_now_nothing_is_sent()
    {
        await CreateStreamAsync("again");
        await _services.PublishAsync("edit.again.a", [1]);
        var storedAt = (await new StreamBrowser(_browser).OpenAsync("again", 1)).Message.StoredAt;
        await CreateStreamAsync("again");
        await _services.PublishAsync("edit.again.a", [2]);

        var answer = await Form.SendFromStreamAsync("again", 1, storedAt, new { subject = "edit.again.a", headers = NoHeaders });

        answer.Status.ShouldBe(HttpStatusCode.Conflict);
        answer.Detail.ShouldNotBeNull().ShouldContain("Nothing was sent");
        (await _services.ReadAllAsync("again")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_receivers_are_those_of_the_subject_as_edited()
    {
        await CreateStreamAsync("seen");
        await _services.AddConsumerAsync("seen", "all");
        await _services.AddConsumerAsync("seen", "other", filters: "edit.seen.b");

        var answer = await Form.FindReceiversAsync("edit.seen.a");

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Body.ShouldBe("""[{"stream":"seen","consumers":["all"]}]""");
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Operator")]
    public async Task Lower_roles_get_403_and_nothing_is_sent(string role)
    {
        await CreateStreamAsync("roles");
        await _services.PublishAsync("edit.roles.a", [1]);
        var id = await fixture.AddFailureAsync("roles", "edit.roles.a");
        using var other = new Browser(fixture.App);
        await SignInAsAsync(other, $"edit-{role}", role);
        var form = new EditForm(other);
        var message = new { subject = "edit.roles.a", headers = NoHeaders };

        (await form.SendFromFailureAsync(id, message)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await form.SendFromStreamAsync("roles", 1, message)).Status.ShouldBe(HttpStatusCode.Forbidden);

        (await _services.ReadAllAsync("roles")).ShouldHaveSingleItem();
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");
    }

    private static byte[] Raw(params string[] headers) =>
        Encoding.UTF8.GetBytes($"NATS/1.0\r\n{string.Concat(headers.Select(header => $"{header}\r\n"))}\r\n");

    private static byte[] ReadHeaders(StoredMessage message) => Convert.FromBase64String(message.Hdrs!);

    private Task CreateStreamAsync(string stream) =>
        _services.CreateStreamAsync(new StreamConfig(stream, [$"edit.{stream}.>"]));

    private async Task SignInAsAsync(Browser browser, string username, string role)
    {
        if (await fixture.Postgres.QueryAsync($"""SELECT count(*) FROM "Users" WHERE "Username" = '{username}'""") == "0")
        {
            await fixture.AddUserAsync(username, role);
        }

        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    private async Task AssertNothingSentAsync(string stream, long id)
    {
        (await _services.ReadAllAsync(stream)).ShouldBeEmpty();
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");
    }

    private Task<string> ReadAuditAsync(long id) =>
        fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "Username", "Action", "FailureId", "Subject", "Result", "Detail")
            FROM "AuditEntries" WHERE "FailureId" = {id}
            """);
}
