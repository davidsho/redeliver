using System.Net;
using System.Text;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// What happens to a message whose subject no stream stores, sent by someone who saw that and accepted it. The tests
/// share one app, so each uses a subject of its own.
/// </summary>
public sealed class UnstoredSubjectTests(AppThatAllowsSending fixture) : IClassFixture<AppThatAllowsSending>, IAsyncLifetime
{
    private static readonly object[] NoHeaders = [];

    private readonly Services _services = new(
        NatsOpts.Default with { Url = fixture.App.Nats.Url, HeaderEncoding = Encoding.UTF8 });
    private readonly Browser _browser = new(fixture.App);

    private EditForm Form => new(_browser);

    private INatsConnection Nats => _services.JetStream.Connection;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task If_nobody_is_listening_the_answer_and_the_audit_log_say_so_and_the_failure_stays_open()
    {
        var id = await fixture.AddFailureAsync("any", "edit.nobody.a");
        var message = new { subject = "edit.nobody.a", headers = NoHeaders, withoutStream = true };

        var copy = await Form.SendFromFailureAsync(id, message);
        var created = await Form.SendNewAsync(message);

        foreach (var answer in new[] { copy, created })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.Body);
            answer.Detail.ShouldBe("Nobody is listening to edit.nobody.a, so nobody received the message.");
        }

        (await ReadResultsAsync("edit.nobody.a")).ShouldBe(["nobodyListening", "nobodyListening"]);
        await AssertOpenAsync(id);
    }

    [Fact]
    public async Task If_somebody_is_listening_the_message_is_sent_as_typed_but_the_failure_stays_open()
    {
        await using var listener = await ListenAsync("edit.heard.a");
        var id = await fixture.AddFailureAsync("any", "edit.heard.a");

        var answer = await Form.SendFromFailureAsync(id, new
        {
            subject = "edit.heard.a",
            headers = new object[] { new { name = "Name", value = "Zoë" } },
            body = "é",
            withoutStream = true
        });

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Body.ShouldBe("""{"stream":null,"sequence":null,"isRecorded":true}""");
        await Nats.PingAsync(Cancellation);
        listener.Msgs.TryRead(out var received).ShouldBeTrue();
        Encoding.UTF8.GetString(received.Data!).ShouldBe("é");
        received.Headers!["Name"].ToString().ShouldBe("Zoë");
        listener.Msgs.TryRead(out _).ShouldBeFalse("It must be sent once");
        (await ReadResultsAsync("edit.heard.a")).ShouldBe(["sent"]);
        await AssertOpenAsync(id);
    }

    /// <summary>The answer is an error, as a service could give, and must not be taken for one of NATS.</summary>
    [Fact]
    public async Task What_a_service_answers_is_ignored()
    {
        await using var listener = await ListenAsync("edit.answers.a");
        var answering = AnswerFirstAsync(listener);

        var answer = await Form.SendNewAsync(new { subject = "edit.answers.a", headers = NoHeaders, body = "a", withoutStream = true });

        await answering;
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Body.ShouldNotContain("broken");
        (await ReadResultsAsync("edit.answers.a")).ShouldBe(["sent"]);
    }

    [Fact]
    public async Task If_a_stream_stores_the_subject_by_then_nothing_is_sent()
    {
        await _services.CreateStreamAsync(new StreamConfig("started", ["edit.started.>"]));
        await using var listener = await ListenAsync("edit.started.a");
        var id = await fixture.AddFailureAsync("any", "edit.started.a");

        var answer = await Form.SendFromFailureAsync(
            id, new { subject = "edit.started.a", headers = NoHeaders, withoutStream = true });

        answer.Status.ShouldBe(HttpStatusCode.PreconditionFailed, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("The stream started has this subject now, so nothing was sent");
        await Nats.PingAsync(Cancellation);
        listener.Msgs.TryRead(out _).ShouldBeFalse();
        (await _services.ReadAllAsync("started")).ShouldBeEmpty();
        (await ReadResultsAsync("edit.started.a")).ShouldBe(["failed"]);
        await AssertOpenAsync(id);
    }

    [Theory]
    [InlineData("elsewhere.a", "ALLOWED_SUBJECTS doesn't allow")]
    [InlineData("$KV.unstored.a", "NATS uses")]
    [InlineData("_INBOX.unstored", "NATS uses")]
    public async Task Subjects_that_are_refused_with_a_stream_are_refused_without_one(string subject, string reason)
    {
        await using var listener = await ListenAsync(subject);

        var answer = await Form.SendNewAsync(new { subject, headers = NoHeaders, body = "a", withoutStream = true });

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain(reason);
        await Nats.PingAsync(Cancellation);
        listener.Msgs.TryRead(out _).ShouldBeFalse();
        (await ReadResultsAsync(subject)).ShouldBe(["refused"]);
    }

    [Fact]
    public async Task A_message_larger_than_NATS_allows_is_refused_with_the_limit()
    {
        var body = new string('a', (1024 * 1024) + 1);

        var answer = await Form.SendNewAsync(new { subject = "edit.big.a", headers = NoHeaders, body, withoutStream = true });

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("1,048,576 bytes");
    }

    private static async Task AnswerFirstAsync(INatsSub<byte[]> listener)
    {
        var request = await listener.Msgs.ReadAsync(Cancellation);
        await request.ReplyAsync("broken"u8.ToArray(), new NatsHeaders { ["Status"] = "500" }, cancellationToken: Cancellation);
    }

    /// <summary>Listens as a service does that uses no stream.</summary>
    private async Task<INatsSub<byte[]>> ListenAsync(string subject)
    {
        var listener = await Nats.SubscribeCoreAsync<byte[]>(subject, cancellationToken: Cancellation);
        await Nats.PingAsync(Cancellation);
        return listener;
    }

    private async Task<IEnumerable<string>> ReadResultsAsync(string subject) =>
        (await new AuditLog(_browser).ReadAsync()).Entries
            .Where(entry => entry.Subject == subject).Select(entry => entry.Result);

    private async Task AssertOpenAsync(long id) =>
        (await new FailureList(_browser).OpenAsync(id)).Failure.Status.ShouldBe("open");
}
