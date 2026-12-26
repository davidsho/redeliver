using System.Diagnostics;
using System.Net;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// What a replay or an edited copy says when NATS or the database fails part way. Each test has servers of its own, because it breaks them.
/// </summary>
public sealed class ReplayErrorTests : IAsyncLifetime
{
    /// <summary>How long the page waits for this answer.</summary>
    private static readonly TimeSpan TimeThePageWaits = TimeSpan.FromSeconds(20);

    private readonly AppThatAllowsSending _servers = new();

    /// <summary>What the page sends for a copy with another subject.</summary>
    private static readonly object Copy = new { subject = "ORDERS.b", headers = Array.Empty<object>() };

    private Browser _browser = null!;

    private FailureList List => new(_browser);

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

    /// <summary>The test answers in place of JetStream, to say that a stream stores the subject but never confirm.</summary>
    [Fact]
    public async Task Without_a_confirmation_the_failure_stays_open_and_nobody_can_send_or_discard_it_meanwhile()
    {
        var id = await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        await _servers.App.Nats.RestartAsync(NatsServer.WithoutJetStream);
        await using var standIn = new NatsConnection(NatsOpts.Default with { Url = _servers.App.Nats.Url });
        // Both end when the connection is disposed.
        _ = NameStreamAsync(standIn, "ORDERS");
        await using var sent = await standIn.SubscribeCoreAsync<byte[]>("ORDERS.a", cancellationToken: Cancellation);
        await standIn.PingAsync(Cancellation);
        var asked = Stopwatch.StartNew();

        var first = List.ReplayAsync(id);
        await sent.Msgs.ReadAsync(Cancellation).AsTask().WaitAsync(TimeThePageWaits, Cancellation);
        var second = await List.ReplayAsync(id);
        var discard = await List.DiscardAsync(id);

        second.Status.ShouldBe(HttpStatusCode.Conflict);
        discard.Status.ShouldBe(HttpStatusCode.Conflict, "The replay's result would overwrite it");
        var answer = await first;
        asked.Elapsed.ShouldBeLessThan(TimeThePageWaits);
        answer.Status.ShouldBe(HttpStatusCode.GatewayTimeout);
        answer.Detail.ShouldNotBeNull().ShouldContain("may or may not have been stored");
        sent.Msgs.TryRead(out _).ShouldBeFalse("It must be sent once");
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("Replay admin Unconfirmed");
    }

    [Fact]
    public async Task NATS_not_answering_is_an_error_that_says_nothing_was_sent()
    {
        var id = await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        await _servers.App.Nats.FreezeAsync();
        var asked = Stopwatch.StartNew();

        var answer = await List.ReplayAsync(id);

        asked.Elapsed.ShouldBeLessThan(TimeThePageWaits);
        answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        answer.Detail.ShouldNotBeNull().ShouldContain("Nothing was sent");
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("Replay admin Failed");
    }

    [Fact]
    public async Task A_replay_that_cannot_be_recorded_is_not_sent()
    {
        await using var services = new Services(_servers.App.Nats);
        await services.CreateStreamAsync("ORDERS");
        var id = await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        await FailOnAsync("INSERT");

        (await List.ReplayAsync(id)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await services.ReadAllAsync("ORDERS")).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_edited_copy_that_cannot_be_recorded_is_not_sent()
    {
        await using var services = new Services(_servers.App.Nats);
        await services.CreateStreamAsync("ORDERS");
        await services.PublishAsync("ORDERS.a", [1]);
        var id = await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        await FailOnAsync("INSERT");

        var form = new EditForm(_browser);
        (await form.SendFromFailureAsync(id, Copy)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await form.SendFromStreamAsync("ORDERS", 1, Copy)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await services.ReadAllAsync("ORDERS")).ShouldHaveSingleItem();
        (await List.OpenAsync(id)).Failure.Version.ShouldBe(0);
    }

    [Fact]
    public async Task An_edited_copy_that_was_stored_but_not_recorded_is_reported_as_stored()
    {
        await using var services = new Services(_servers.App.Nats);
        await services.CreateStreamAsync("ORDERS");
        await services.PublishAsync("ORDERS.a", [1]);
        await FailOnAsync("UPDATE");

        var answer = await new EditForm(_browser).SendFromStreamAsync("ORDERS", 1, Copy);

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Read("sequence").ShouldBe("2");
        answer.Read("isRecorded").ShouldBe("False");
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("SendEditedCopy admin Unknown");
    }

    [Fact]
    public async Task Without_a_confirmation_an_edited_copy_is_not_reported_as_sent_and_the_failure_stays_open()
    {
        var id = await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        await _servers.App.Nats.RestartAsync(NatsServer.WithoutJetStream);
        await using var standIn = new NatsConnection(NatsOpts.Default with { Url = _servers.App.Nats.Url });
        // Both end when the connection is disposed.
        _ = NameStreamAsync(standIn, "ORDERS");
        await using var sent = await standIn.SubscribeCoreAsync<byte[]>("ORDERS.b", cancellationToken: Cancellation);
        await standIn.PingAsync(Cancellation);

        var answer = await new EditForm(_browser).SendFromFailureAsync(id, Copy);

        answer.Status.ShouldBe(HttpStatusCode.GatewayTimeout);
        answer.Detail.ShouldNotBeNull().ShouldContain("may or may not have been stored");
        sent.Msgs.TryRead(out _).ShouldBeTrue("It should have been sent");
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("SendEditedCopy admin Unconfirmed");
    }

    [Fact]
    public async Task If_only_the_result_cannot_be_recorded_the_user_still_learns_that_the_message_was_stored()
    {
        await using var services = new Services(_servers.App.Nats);
        await services.CreateStreamAsync("ORDERS");
        var id = await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        await FailOnAsync("UPDATE");

        var answer = await List.ReplayAsync(id, version: 0);

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Read("sequence").ShouldBe("1");
        answer.Read("isRecorded").ShouldBe("False");
        (await List.ReplayAsync(id, version: 0)).Status.ShouldBe(HttpStatusCode.Conflict);
        (await services.ReadAllAsync("ORDERS")).ShouldHaveSingleItem();
        (await _servers.Postgres.ReadAuditAsync())[^1].ShouldBe("Replay admin Unknown");
    }

    /// <summary>Someone has given Redeliver's own stream another subject.</summary>
    [Fact]
    public async Task A_subject_in_Redelivers_own_stream_is_refused()
    {
        await using var services = new Services(_servers.App.Nats);
        await services.WaitForStreamAsync("REDELIVER_FAILURES");
        await services.CreateStreamAsync(new StreamConfig("REDELIVER_FAILURES", ["own.>"]));
        var id = await _servers.AddFailureAsync("REDELIVER_FAILURES", "own.a");

        var answer = await List.ReplayAsync(id);
        var copy = await new EditForm(_browser).SendFromFailureAsync(
            id, new { subject = "own.b", headers = Array.Empty<object>() }, version: 1);

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        copy.Status.ShouldBe(HttpStatusCode.Forbidden);
        copy.Detail.ShouldNotBeNull().ShouldContain("REDELIVER_FAILURES");
        (await services.ReadAllAsync("REDELIVER_FAILURES")).ShouldBeEmpty();
        (await _servers.Postgres.ReadAuditAsync())[^2..]
            .ShouldBe(["Replay admin Refused", "SendEditedCopy admin Refused"]);
    }

    /// <summary>Says that this stream stores the subject. The client asks for more until a page is empty.</summary>
    private static async Task NameStreamAsync(NatsConnection nats, string stream)
    {
        await foreach (var request in nats.SubscribeAsync<string>("$JS.API.STREAM.NAMES"))
        {
            var isFirstPage = !request.Data!.Contains("\"offset\":1", StringComparison.Ordinal);
            await request.ReplyAsync($$"""{"total":1,"streams":[{{(isFirstPage ? $"\"{stream}\"" : "")}}]}""");
        }
    }

    private async Task FailOnAsync(string statement) =>
        await _servers.Postgres.QueryAsync(
            $"""
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE {statement} ON "AuditEntries" EXECUTE FUNCTION fail();
            """);
}
