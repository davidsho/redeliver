using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// What a bulk replay does when NATS or the database fails part way. Each test has servers of its own, because it breaks
/// them.
/// </summary>
public sealed class BulkReplayErrorTests : IAsyncLifetime
{
    private readonly AppWithAdmin _servers = new();

    private Browser _browser = null!;
    private Services _services = null!;

    private BulkReplayJobs Jobs => new(_browser);

    public async ValueTask InitializeAsync()
    {
        await _servers.InitializeAsync();
        _browser = new Browser(_servers.App);
        _services = new Services(_servers.App.Nats);
        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        await _services.CreateStreamAsync("ORDERS");
    }

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
        await _servers.DisposeAsync();
    }

    [Fact]
    public async Task It_is_interrupted_once_NATS_has_not_answered_for_5_messages_in_a_row()
    {
        await AddAsync(8);
        var id = await Jobs.StartAsync("", rate: 1);
        await Jobs.WaitUntilSentAsync(id, 1);

        await _servers.App.Nats.RestartAsync(NatsServer.WithoutJetStream);
        var job = await Jobs.WaitUntilEndedAsync(id);

        job.State.ShouldBe("interrupted");
        job.Problem.ShouldNotBeNull().ShouldContain("5 messages in a row");
        // Another can have been sent before NATS stopped.
        (job.Failed, job.Skipped, job.Remaining).ShouldBe((5, 0, 3 - job.Sent));
        job.Items.ShouldAllBe(item => item.Outcome == "failed" && item.Detail!.Contains("NATS didn't"));
        (await new FailureList(_browser).ReadAsync("?status=open")).Count.ShouldBe(8 - job.Sent);

        // It doesn't count as running, and can still be cancelled.
        await _servers.App.Nats.RestartAsync(NatsServer.WithJetStream);
        await _services.WaitForStreamAsync("ORDERS");
        var next = await Jobs.StartAsync("");
        (await Jobs.CancelAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);
        var cancelled = await Jobs.ReadAsync(id);
        (cancelled.State, cancelled.Problem, cancelled.EndedAt).ShouldBe(("cancelled", job.Problem, job.EndedAt));
        (await Jobs.WaitUntilEndedAsync(next)).State.ShouldBe("finished");
    }

    [Fact]
    public async Task It_is_interrupted_if_the_next_replay_cannot_be_recorded()
    {
        await AddAsync(3);
        await FailOnAsync("INSERT", "AuditEntries", "NEW.\"Action\" = 'Replay'");

        var job = await Jobs.WaitUntilEndedAsync(await Jobs.StartAsync(""));

        job.State.ShouldBe("interrupted");
        job.Problem.ShouldNotBeNull().ShouldContain("couldn't record");
        job.Counts.ShouldBe((0, 0, 0, 3));
        (await _services.ReadAllAsync("ORDERS")).ShouldBeEmpty();
        (await new FailureList(_browser).ReadAsync("?status=open")).Count.ShouldBe(3);
    }

    [Fact]
    public async Task If_the_start_cannot_be_recorded_nothing_starts()
    {
        await AddAsync(1);
        var seen = await Jobs.PreviewAsync("");
        await FailOnAsync("INSERT", "AuditEntries", "true");

        (await Jobs.AskToStartAsync("", seen, rate: 50)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await Jobs.ListAsync()).BulkReplays.ShouldBeEmpty();
        (await _services.ReadAllAsync("ORDERS")).ShouldBeEmpty();
    }

    [Fact]
    public async Task If_resuming_cannot_be_recorded_it_stays_interrupted_and_nothing_is_sent()
    {
        await AddAsync(3);
        await FailOnAsync("INSERT", "AuditEntries", "NEW.\"Action\" IN ('Replay', 'ResumeBulkReplay')");
        var id = await Jobs.StartAsync("");
        var interrupted = await Jobs.WaitUntilEndedAsync(id);
        interrupted.State.ShouldBe("interrupted");

        (await Jobs.ResumeAsync(id)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        var job = await Jobs.ReadAsync(id);
        (job.State, job.Problem, job.EndedAt, job.ResumedBy).ShouldBe(("interrupted", interrupted.Problem, interrupted.EndedAt, null));
        (await _services.ReadAllAsync("ORDERS")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_result_that_cannot_be_saved_at_first_is_saved_later_and_nothing_is_sent_twice()
    {
        await AddAsync(2);
        await FailOnAsync("UPDATE", "BulkReplayItems", "true");
        var id = await Jobs.StartAsync("");
        await _servers.App.WaitForLogAsync(
            "Redeliver.BulkReplays.BulkReplayRunner", entry => entry.Message.Contains("keeps trying", StringComparison.Ordinal));
        (await Jobs.ReadAsync(id)).Counts.ShouldBe((0, 0, 0, 2));

        await _servers.Postgres.QueryAsync("""DROP TRIGGER fail ON "BulkReplayItems" """);
        var job = await Jobs.WaitUntilEndedAsync(id);

        job.State.ShouldBe("finished");
        job.Counts.ShouldBe((2, 0, 0, 0));
        (await _services.ReadAllAsync("ORDERS")).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_message_that_was_sent_but_not_recorded_as_replayed_is_counted_and_listed()
    {
        await AddAsync(1);
        await FailOnAsync("UPDATE", "AuditEntries", "true");

        var job = await Jobs.WaitUntilEndedAsync(await Jobs.StartAsync(""));

        job.Counts.ShouldBe((1, 0, 0, 0));
        job.Items.ShouldHaveSingleItem().Detail.ShouldNotBeNull().ShouldContain("Don't replay it again");
        // The failure is still open, so another would send it again.
        var preview = await Jobs.PreviewAsync("");
        (preview.Count, preview.MaybeStored).ShouldBe((1, 1));
    }

    private async Task AddAsync(int count)
    {
        for (var number = 0; number < count; number++)
        {
            await _servers.AddFailureAsync("ORDERS", "ORDERS.a");
        }
    }

    private async Task FailOnAsync(string statement, string table, string condition) =>
        await _servers.Postgres.QueryAsync(
            $"""
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE {statement} ON "{table}" FOR EACH ROW WHEN ({condition}) EXECUTE FUNCTION fail();
            """);
}
