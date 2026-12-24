using System.Net;

using NATS.Client.Core;
using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What happens to failures when the app, NATS or its settings change. Each test has servers of its own.</summary>
public sealed class FailureCaptureTests : IAsyncLifetime
{
    private const string Terminations = "$JS.EVENT.ADVISORY.CONSUMER.MSG_TERMINATED.>";
    private const string OwnStream = "REDELIVER_FAILURES";

    private NatsServer _nats = null!;
    private PostgresServer _postgres = null!;
    private Services _services = null!;
    private RedeliverApp? _app;
    private Browser? _browser;

    private FailureList List => new(_browser!);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _nats = await NatsServer.StartNewAsync();
        _postgres = await PostgresServer.StartNewAsync();
        _services = new Services(_nats);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAppAsync();
        await _services.DisposeAsync();
        await _nats.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task Failures_announced_while_the_app_is_stopped_appear_once_each_when_it_returns()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(1);
        await List.WaitForCountAsync(1, FailureList.TimeToAppear);
        await StopAppAsync();

        await TerminateAsync(3);
        await StartAppAsync();

        await AssertListsSequencesAsync(1, 2, 3, 4);
    }

    [Fact]
    public async Task Failures_from_before_the_first_start_do_not_appear()
    {
        await CreateOrdersAsync();
        await TerminateAsync(1);

        await StartAppAsync();
        await TerminateAsync(1);

        await AssertListsSequencesAsync(2);
    }

    [Fact]
    public async Task An_app_that_stops_partway_through_capturing_loses_and_duplicates_nothing()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await _postgres.QueryAsync(
            """
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE INSERT ON "Failures" FOR EACH ROW WHEN (NEW."Sequence" = 2) EXECUTE FUNCTION fail();
            """);
        await TerminateAsync(3);
        // It has taken all three, saved the first, and can't save the second.
        (await List.WaitForCaptureStateAsync("notRunning")).Capture.State.ShouldBe("notRunning");
        await StopAppAsync();

        await _postgres.QueryAsync("""DROP TRIGGER fail ON "Failures" """);
        await StartAppAsync();

        await AssertListsSequencesAsync(1, 2, 3);
    }

    [Fact]
    public async Task Failures_still_appear_after_NATS_restarts()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await _nats.RestartAsync(NatsServer.WithJetStream + " --store_dir /tmp/kept");
        await CreateOrdersAsync();

        await _nats.RestartAsync(NatsServer.WithJetStream + " --store_dir /tmp/kept");
        (await List.WaitForCaptureStateAsync("running")).Capture.State.ShouldBe("running");
        await TerminateAsync(1);

        await AssertListsSequencesAsync(1);
    }

    [Fact]
    public async Task A_failure_never_shows_the_message_of_a_stream_that_was_created_later()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await StopAppAsync();
        await TerminateAsync(1);

        // The new stream's first message has the same sequence as the one that failed.
        await CreateOrdersAsync();
        await _services.PublishAsync("ORDERS.other", [2]);
        await StartAppAsync();

        var failure = (await List.WaitForCountAsync(1, FailureList.TimeToRecover)).ShouldHaveSingleItem();
        failure.IsMessageAvailable.ShouldBeFalse();
        failure.Subject.ShouldBeNull();
    }

    [Fact]
    public async Task A_failure_whose_stream_was_deleted_is_listed_without_its_message()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await StopAppAsync();
        await TerminateAsync(1);

        await _services.DeleteStreamIfAnyAsync("ORDERS");
        await StartAppAsync();

        (await List.WaitForCountAsync(1, FailureList.TimeToRecover)).ShouldHaveSingleItem()
            .IsMessageAvailable.ShouldBeFalse();
    }

    [Theory]
    [InlineData("$JS.EVENT.ADVISORY.>")]
    [InlineData("$JS.EVENT.ADVISORY.CONSUMER.MSG_TERMINATED.ORDERS.*")]
    public async Task Another_stream_that_records_announcements_is_named_and_capture_starts_once_it_is_gone(
        string subject)
    {
        await _services.JetStream.CreateStreamAsync(new StreamConfig("AUDIT", [subject]), Cancellation);
        await StartAppAsync(captureState: "blockedByStream");

        (await List.ReadAsync()).Capture.ShouldBe(new ReportedCapture("blockedByStream", "AUDIT"));
        (await _browser!.ReadSessionAsync()).Status.ShouldBe(HttpStatusCode.OK, "the rest should still work");

        await _services.DeleteStreamIfAnyAsync("AUDIT");
        (await List.WaitForCaptureStateAsync("running")).Capture.ShouldBe(new ReportedCapture("running", null));
    }

    [Fact]
    public async Task A_stream_that_happens_to_have_the_same_name_is_left_alone()
    {
        await _services.JetStream.CreateStreamAsync(new StreamConfig(OwnStream, ["theirs.>"]), Cancellation);

        await StartAppAsync(captureState: "blockedByStream");

        (await List.ReadAsync()).Capture.Stream.ShouldBe(OwnStream);
        var theirs = (await _services.JetStream.GetStreamAsync(OwnStream, cancellationToken: Cancellation)).Info;
        theirs.Config.Subjects.ShouldBe(["theirs.>"]);
        theirs.State.ConsumerCount.ShouldBe(0);
    }

    [Fact]
    public async Task Capture_carries_on_after_its_stream_is_deleted()
    {
        await StartAppAsync();
        await CreateOrdersAsync();

        await _services.DeleteStreamIfAnyAsync(OwnStream);
        await WaitUntilRecordingAsync();
        await TerminateAsync(1);

        await AssertListsSequencesAsync(1);
    }

    [Fact]
    public async Task Failures_disappear_after_30_days()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(2);
        await AssertListsSequencesAsync(1, 2);

        await MakeOlderAsync(sequence: 1, "30 days");
        await MakeOlderAsync(sequence: 2, "29 days 23 hours");
        await AssertListsSequencesAsync(2);
        await RestartAppAsync();

        // Deleted too, soon after the app starts.
        await AssertStoredCountBecomesAsync("1");
        await AssertListsSequencesAsync(2);
    }

    [Fact]
    public async Task The_time_that_failures_are_kept_can_be_changed()
    {
        await StartAppAsync();
        await CreateOrdersAsync();
        await TerminateAsync(1);
        await AssertListsSequencesAsync(1);
        await MakeOlderAsync(sequence: 1, "3 days");

        await RestartAppAsync(retentionDays: "4");
        await AssertListsSequencesAsync(1);
        await RestartAppAsync(retentionDays: "2");

        (await List.ReadAsync()).Failures.ShouldBeEmpty();
        await AssertStoredCountBecomesAsync("0");
        (await _services.JetStream.GetStreamAsync(OwnStream, cancellationToken: Cancellation))
            .Info.Config.MaxAge.ShouldBe(TimeSpan.FromDays(2));
    }

    [Fact]
    public async Task Capture_needs_only_the_NATS_permissions_in_the_README()
    {
        await _nats.RestartWithConfigAsync(
            $$"""
            jetstream { store_dir: /tmp/limited }
            no_auth_user: redeliver
            authorization {
              users: [
                { user: team, password: team }
                { user: redeliver, password: redeliver, permissions: {
                    publish: [{{string.Join(", ", ReadPermissions("Publish"))}}]
                    subscribe: [{{string.Join(", ", ReadPermissions("Subscribe"))}}]
                } }
              ]
            }
            """);
        await _services.DisposeAsync();
        _services = new Services(NatsOpts.Default with
        {
            Url = _nats.Url,
            AuthOpts = NatsAuthOpts.Default with { Username = "team", Password = "team" }
        });
        await StartAppAsync();
        await CreateOrdersAsync();

        await TerminateAsync(1);

        await AssertListsSequencesAsync(1);
        var own = await _services.JetStream.GetStreamAsync(OwnStream, cancellationToken: Cancellation);
        own.Info.State.Messages.ShouldBe(0, "the announcement should have been acknowledged");
    }

    /// <summary>The subjects in the README's table row, quoted for the server's configuration.</summary>
    private static IEnumerable<string> ReadPermissions(string row)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Redeliver.slnx")))
        {
            folder = folder.Parent!;
        }

        return File.ReadLines(Path.Combine(folder.FullName, "README.md"))
            .Single(line => line.StartsWith($"| {row} |", StringComparison.Ordinal))
            .Split('`').Where((_, index) => index % 2 == 1)
            .Select(subject => $"\"{subject}\"");
    }

    private async Task StartAppAsync(string retentionDays = "", string captureState = "running")
    {
        _app = new RedeliverApp(_nats, postgres: _postgres.ConnectionString, retentionDays: retentionDays);
        _browser = new Browser(_app);
        (await _app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
        if ((await _browser.ReadSetupAsync()).Read("needed") == "True")
        {
            await _browser.SetUpAsync(await _app.ReadSetupCodeAsync(), AppWithAdmin.Admin, AppWithAdmin.Password);
        }

        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        (await List.WaitForCaptureStateAsync(captureState)).Capture.State.ShouldBe(captureState);
    }

    private async Task StopAppAsync()
    {
        _browser?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
        }
    }

    private async Task RestartAppAsync(string retentionDays = "")
    {
        await StopAppAsync();
        await StartAppAsync(retentionDays);
    }

    /// <summary>Creates the stream again if there is one.</summary>
    private async Task CreateOrdersAsync()
    {
        await _services.CreateStreamAsync("ORDERS");
        await _services.AddConsumerAsync("ORDERS", "billing");
    }

    private async Task TerminateAsync(int count)
    {
        for (var message = 0; message < count; message++)
        {
            await _services.PublishAsync("ORDERS.created", [1]);
            await _services.TerminateNextAsync("ORDERS", "billing");
        }
    }

    private async Task WaitUntilRecordingAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        var streams = new List<string>();
        while (streams.Count == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
            await foreach (var name in _services.JetStream.ListStreamNamesAsync(Terminations, timeout.Token))
            {
                streams.Add(name);
            }
        }
    }

    private async Task AssertListsSequencesAsync(params long[] sequences) =>
        (await List.WaitForAsync(
            answer => answer.Failures.Count == sequences.Length, FailureList.TimeToRecover))
        .Failures.Select(failure => failure.Sequence).Order().ShouldBe(sequences);

    private async Task MakeOlderAsync(long sequence, string age) =>
        await _postgres.QueryAsync(
            $"""UPDATE "Failures" SET "AnnouncedAt" = now() - interval '{age}' WHERE "Sequence" = {sequence}""");

    private async Task AssertStoredCountBecomesAsync(string expected)
    {
        using var timeout = new CancellationTokenSource(FailureList.TimeToRecover);
        var count = await ReadStoredCountAsync();
        while (count != expected && !timeout.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
            count = await ReadStoredCountAsync();
        }

        count.ShouldBe(expected);
    }

    private Task<string> ReadStoredCountAsync() => _postgres.QueryAsync("""SELECT count(*) FROM "Failures" """);
}
