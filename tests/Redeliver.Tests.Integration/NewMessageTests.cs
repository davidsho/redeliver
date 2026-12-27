using System.Net;
using System.Text;

using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// What a message written in Redeliver sends, and when it is refused. The tests share one app, so each uses a stream of
/// its own, which stores the subjects that start with "edit." and its name.
/// </summary>
public sealed class NewMessageTests(AppThatAllowsSending fixture) : IClassFixture<AppThatAllowsSending>, IAsyncLifetime
{
    private static readonly object[] NoHeaders = [];

    private readonly Services _services = new(fixture.App.Nats);
    private readonly Browser _browser = new(fixture.App);

    private EditForm Form => new(_browser);

    public async ValueTask InitializeAsync() =>
        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task The_form_starts_empty_and_shows_where_the_message_can_be_sent()
    {
        var draft = await Form.StartAsync(EditForm.OfNewMessage);

        draft.Subject.ShouldBeEmpty();
        draft.Headers.ShouldBeEmpty();
        draft.Body.ShouldBe(new ReportedDraftBody(0, ""));
        draft.AllowedSubjects.ShouldContain("edit.*.a");
    }

    [Fact]
    public async Task Sends_exactly_what_was_typed_and_records_it_without_its_body()
    {
        await CreateStreamAsync("typed");
        var headers = new object[]
        {
            new { name = "Name", value = "Zoë: 1" }, new { name = "Tag", value = "one" }, new { name = "Tag", value = " two " },
            new { name = "Empty", value = "" }
        };

        var answer = await Form.SendNewAsync(new { subject = "edit.typed.a", headers, body = "\n{ \"secret\": \"é😀\t\0\" \r\n" });

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Read("stream").ShouldBe("typed");
        answer.Read("sequence").ShouldBe("1");
        answer.Read("isRecorded").ShouldBe("True");
        var stored = (await _services.ReadAllAsync("typed")).ShouldHaveSingleItem();
        stored.Subject.ShouldBe("edit.typed.a");
        stored.Data.ToArray().ShouldBe("\n{ \"secret\": \"é😀\t\0\" \r\n"u8.ToArray());
        Encoding.UTF8.GetString(Convert.FromBase64String(stored.Hdrs!)).ShouldBe(
            "NATS/1.0\r\nName: Zoë: 1\r\nTag: one\r\nTag:  two \r\nEmpty: \r\n\r\n");
        var entry = await ReadOnlyEntryAsync("edit.typed.a");
        entry.Username.ShouldBe(AppWithAdmin.Admin);
        entry.FailureId.ShouldBeNull();
        entry.OriginalStream.ShouldBeNull();
        entry.Result.ShouldBe("succeeded");
        entry.Detail.ShouldBe("Stored in typed at sequence 1");
        (await fixture.Postgres.QueryAsync("""SELECT string_agg(entry::text, ' ') FROM "AuditEntries" entry"""))
            .ShouldNotContain("secret");
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task The_body_can_be_empty(string? body)
    {
        await CreateStreamAsync("empty");

        var answer = await Form.SendNewAsync(new { subject = "edit.empty.a", headers = NoHeaders, body });

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        (await _services.ReadAllAsync("empty")).ShouldHaveSingleItem().Data.Length.ShouldBe(0);
    }

    [Fact]
    public async Task A_message_larger_than_NATS_allows_is_refused_with_the_limit()
    {
        const int limit = 1024 * 1024;
        await CreateStreamAsync("large");

        var largest = await Form.SendNewAsync(
            new { subject = "edit.large.a", headers = NoHeaders, body = new string('a', limit) });
        var tooLarge = await Form.SendNewAsync(
            new { subject = "edit.large.a", headers = NoHeaders, body = new string('a', limit + 1) });

        largest.Status.ShouldBe(HttpStatusCode.OK, largest.Body);
        tooLarge.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, tooLarge.Body);
        tooLarge.Detail.ShouldNotBeNull().ShouldContain("1,048,576 bytes");
        (await _services.ReadAllAsync("large")).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("Bad\nname", "1", "\"Bad\nname\"")]
    [InlineData("Bad name", "1", "\"Bad name\"")]
    [InlineData("Bad:name", "1", "\"Bad:name\"")]
    [InlineData("Zoë", "1", "\"Zoë\"")]
    [InlineData("Good", "1\r\nOther: 2", "\"Good\"")]
    [InlineData("Good", "1\n", "\"Good\"")]
    [InlineData("Good", "1\r", "\"Good\"")]
    [InlineData("Nats-Msg-Id", "1", "Nats-Msg-Id")]
    public async Task A_header_that_must_not_be_sent_is_refused_and_named(string name, string value, string named)
    {
        await CreateStreamAsync("headers");
        var headers = new[] { new { name = "Fine", value = "1" }, new { name, value } };

        var answer = await Form.SendNewAsync(new { subject = "edit.headers.a", headers, body = "a" });

        answer.Status.ShouldBe(HttpStatusCode.BadRequest, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain(named);
        (await _services.ReadAllAsync("headers")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("other.a", "ALLOWED_SUBJECTS doesn't allow")]
    [InlineData("$KV.settings.b", "NATS uses")]
    [InlineData("_INBOX.b", "NATS uses")]
    public async Task Other_subjects_and_those_with_a_meaning_to_NATS_are_refused_and_recorded(string subject, string reason)
    {
        await _services.CreateStreamAsync(new StreamConfig("other", ["other.>"]));

        var answer = await Form.SendNewAsync(new { subject, headers = NoHeaders, body = "a" });

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain(reason);
        (await ReadOnlyEntryAsync(subject)).Result.ShouldBe("refused");
        (await _services.ReadAllAsync("other")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("edit.*.a")]
    [InlineData("edit.wide.a b")]
    public async Task Wildcards_and_subjects_that_are_not_valid_are_refused(string subject)
    {
        var answer = await Form.SendNewAsync(new { subject, headers = NoHeaders, body = "a" });

        answer.Status.ShouldBe(HttpStatusCode.BadRequest, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("subject");
    }

    private Task CreateStreamAsync(string stream) =>
        _services.CreateStreamAsync(new StreamConfig(stream, [$"edit.{stream}.>"]));

    private async Task<ReportedEntry> ReadOnlyEntryAsync(string subject) =>
        (await new AuditLog(_browser).ReadAsync("?action=sendNewMessage")).Entries
            .Where(entry => entry.Subject == subject).ShouldHaveSingleItem();
}
