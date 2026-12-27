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

    /// <summary>What it sends once the user has accepted that no stream stores the subject.</summary>
    private static readonly object MessageWithoutStream =
        new { subject = "ORDERS.b", headers = Array.Empty<object>(), withoutStream = true };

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

    [Fact]
    public Task Without_a_stream_it_says_that_the_message_may_have_been_sent_when_NATS_stops_answering() =>
        AssertMaybeSentAsync(network => network.LosesDataAfter = "PUB ORDERS.b ");

    /// <summary>
    /// The connection closes just before the message is sent. The client opens another and asks over that one, whose
    /// answer says nothing about a message that was lost with the first.
    /// </summary>
    [Fact]
    public Task Without_a_stream_it_says_that_the_message_may_have_been_sent_when_the_connection_was_replaced() =>
        AssertMaybeSentAsync(network => network.ClosesAfter = "stream_names_response");

    /// <summary>NATS drops the message, and says so only in an error that names the subject.</summary>
    [Fact]
    public async Task Without_a_stream_it_says_that_nothing_was_sent_when_NATS_does_not_permit_the_subject()
    {
        await _servers.App.Nats.RestartWithConfigAsync(
            """
            jetstream { store_dir: /tmp/limited }
            no_auth_user: redeliver
            authorization {
              users: [ { user: redeliver, password: redeliver, permissions: { publish: { deny: ["ORDERS.>"] } } } ]
            }
            """);
        await using var services = new Services(_servers.App.Nats);
        await using var listener = await services.JetStream.Connection.SubscribeCoreAsync<byte[]>(
            "ORDERS.b", cancellationToken: Cancellation);
        await services.JetStream.Connection.PingAsync(Cancellation);

        var answer = await Form.SendNewAsync(MessageWithoutStream);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("doesn't let Redeliver's user publish to ORDERS.b");
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("SendNewMessage admin Failed");
    }

    private static async Task AssertMaybeSentAsync(Action<LossyNetwork> fail)
    {
        await using var nats = await NatsServer.StartNewAsync();
        using var network = new LossyNetwork(new Uri(nats.Url).Port);
        await using var app = new RedeliverApp(
            nats, postgres: (await PostgresDatabase.CreateAsync()).ConnectionString, allowedSubjects: "ORDERS.>",
            natsUrl: $"nats://127.0.0.1:{network.Port}");
        using var browser = new Browser(app);
        await browser.SetUpAsync(await app.ReadSetupCodeAsync(), AppWithAdmin.Admin, AppWithAdmin.Password);
        await browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);

        fail(network);
        var answer = await new EditForm(browser).SendNewAsync(MessageWithoutStream);

        answer.Status.ShouldBe(HttpStatusCode.GatewayTimeout, answer.Body);
        answer.Detail.ShouldBe("NATS didn't answer, so the message may or may not have been sent.");
        (await new AuditLog(browser).ReadAsync("?action=sendNewMessage")).Entries
            .ShouldHaveSingleItem().Result.ShouldBe("unconfirmed");
    }

    private async Task FailOnAsync(string statement) =>
        await _servers.Postgres.QueryAsync(
            $"""
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE {statement} ON "AuditEntries" EXECUTE FUNCTION fail();
            """);
}
