using System.Net;

using NATS.Client.Core;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// What an edited copy or a new message says when NATS or the database fails part way. Each test has an app and a
/// database of its own, because it breaks them.
/// </summary>
public sealed class EditedMessageErrorTests : IAsyncLifetime
{
    /// <summary>What the page sends for a copy with another subject, or for a new message.</summary>
    private static readonly object Message = new { subject = "ORDERS.b", headers = Array.Empty<object>() };

    private readonly AppThatAllowsSending _servers = new();

    private Browser _browser = null!;

    private FailureList List => new(_browser);

    private EditForm Form => new(_browser);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _servers.InitializeAsync();
        _browser = new Browser(_servers.App);
        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _servers.DisposeAsync();
    }

    [Fact]
    public async Task A_message_that_cannot_be_recorded_is_not_sent()
    {
        await using var services = new Services(_servers.App.Nats);
        await services.CreateStreamAsync("ORDERS");
        await services.PublishAsync("ORDERS.a", [1]);
        var id = await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        await FailOnAsync("INSERT");

        (await Form.SendFromFailureAsync(id, Message)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await Form.SendFromStreamAsync("ORDERS", 1, Message)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await Form.SendNewAsync(Message)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await services.ReadAllAsync("ORDERS")).ShouldHaveSingleItem();
        (await List.OpenAsync(id)).Failure.Version.ShouldBe(0);
    }

    [Fact]
    public async Task If_only_the_result_cannot_be_recorded_the_user_still_learns_that_the_copy_was_stored()
    {
        await using var services = new Services(_servers.App.Nats);
        await services.CreateStreamAsync("ORDERS");
        await services.PublishAsync("ORDERS.a", [1]);
        await FailOnAsync("UPDATE");

        var answer = await Form.SendFromStreamAsync("ORDERS", 1, Message);

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Read("sequence").ShouldBe("2");
        answer.Read("isRecorded").ShouldBe("False");
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("SendEditedCopy admin Unknown");
    }

    [Fact]
    public async Task Without_a_confirmation_the_copy_is_not_reported_as_stored_and_the_failure_stays_open()
    {
        var id = await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        await _servers.App.Nats.RestartAsync(NatsServer.WithoutJetStream);
        await using var standIn = new JetStreamStandIn(_servers.App.Nats);
        // The client asks for more until a page is empty.
        await standIn.AnswerAsync(
            "STREAM.NAMES", """{"total":1,"streams":["ORDERS"]}""", """{"total":1,"streams":[]}""");
        await using var nats = new NatsConnection(NatsOpts.Default with { Url = _servers.App.Nats.Url });
        await using var sent = await nats.SubscribeCoreAsync<byte[]>("ORDERS.b", cancellationToken: Cancellation);
        await nats.PingAsync(Cancellation);

        var answer = await Form.SendFromFailureAsync(id, Message);

        answer.Status.ShouldBe(HttpStatusCode.GatewayTimeout, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("may or may not have been stored");
        sent.Msgs.TryRead(out _).ShouldBeTrue("It should have been sent");
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("SendEditedCopy admin Unconfirmed");
    }

    [Fact]
    public async Task Without_a_confirmation_a_new_message_is_not_reported_as_stored()
    {
        await _servers.App.Nats.RestartAsync(NatsServer.WithoutJetStream);
        await using var standIn = new JetStreamStandIn(_servers.App.Nats);
        await standIn.AnswerAsync(
            "STREAM.NAMES", """{"total":1,"streams":["ORDERS"]}""", """{"total":1,"streams":[]}""");

        var answer = await Form.SendNewAsync(Message);

        answer.Status.ShouldBe(HttpStatusCode.GatewayTimeout, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("may or may not have been stored");
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("SendNewMessage admin Unconfirmed");
    }

    private async Task FailOnAsync(string statement) =>
        await _servers.Postgres.QueryAsync(
            $"""
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE {statement} ON "AuditEntries" EXECUTE FUNCTION fail();
            """);
}
