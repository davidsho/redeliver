using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Discarding a failure and reopening it. The tests share one app, so each uses a stream of its own.</summary>
public sealed class DiscardTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private readonly Services _services = new(fixture.App.Nats);
    private readonly Browser _browser = new(fixture.App);

    private FailureList List => new(_browser);

    public async ValueTask InitializeAsync() => await SignInAsAsync(_browser, "operator", "Operator");

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task Moves_the_failure_from_the_open_list_to_the_discarded_and_records_why()
    {
        var id = await fixture.AddFailureAsync("MOVES", "MOVES.a");

        var answer = await List.DiscardAsync(id, "  A test order  ");

        answer.Status.ShouldBe(HttpStatusCode.NoContent, answer.Body);
        (await List.ReadAsync("?stream=MOVES&status=open")).Failures.ShouldBeEmpty();
        (await List.ReadAsync("?stream=MOVES&status=discarded")).Failures.ShouldHaveSingleItem().Id.ShouldBe(id);
        (await ReadAuditAsync(id)).ShouldBe("operator|Discard|Succeeded|A test order");
    }

    [Fact]
    public async Task The_original_message_stays_in_its_stream_unchanged()
    {
        await _services.CreateStreamAsync("KEPT");
        await _services.PublishAsync("KEPT.a", [0xff, 0x00], new() { ["Name"] = "value" });
        var before = await DescribeOnlyMessageAsync("KEPT");
        var id = await fixture.AddFailureAsync("KEPT", "KEPT.a");

        (await List.DiscardAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await DescribeOnlyMessageAsync("KEPT")).ShouldBe(before);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task The_reason_is_optional(string? reason)
    {
        var id = await fixture.AddFailureAsync("OPTIONAL", "OPTIONAL.a");

        (await List.DiscardAsync(id, reason)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await ReadAuditAsync(id)).ShouldBe("operator|Discard|Succeeded");
    }

    [Fact]
    public async Task A_request_can_leave_out_the_reason()
    {
        var id = await fixture.AddFailureAsync("LEFT_OUT", "LEFT_OUT.a");

        var answer = await _browser.SendAsync(HttpMethod.Post, $"/api/failures/{id}/discard", new { version = 0 });

        answer.Status.ShouldBe(HttpStatusCode.NoContent, answer.Body);
    }

    [Fact]
    public async Task The_reason_can_have_500_characters()
    {
        var id = await fixture.AddFailureAsync("LONGEST", "LONGEST.a");
        var reason = new string('é', 500);

        (await List.DiscardAsync(id, reason)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await ReadAuditAsync(id)).ShouldEndWith(reason);
    }

    [Theory]
    [InlineData(501, 'a')]
    [InlineData(1, '\0')]
    public async Task A_reason_that_is_too_long_or_cannot_be_stored_is_refused(int length, char character)
    {
        var id = await fixture.AddFailureAsync("REASON", "REASON.a");

        var answer = await List.DiscardAsync(id, new string(character, length));

        answer.Status.ShouldBe(HttpStatusCode.BadRequest, answer.Body);
        answer.Detail.ShouldNotBeNull().ShouldContain("500 characters");
        await AssertUntouchedAsync(id, "open");
    }

    [Fact]
    public async Task A_discarded_failure_can_be_reopened()
    {
        var id = await fixture.AddFailureAsync("REOPENED", "REOPENED.a");
        await List.DiscardAsync(id, "By mistake");

        (await List.ReopenAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await List.ReadAsync("?stream=REOPENED&status=open")).Failures.ShouldHaveSingleItem().Id.ShouldBe(id);
        (await ReadAuditAsync(id)).ShouldBe("operator|Discard|Succeeded|By mistake\noperator|Reopen|Succeeded");
    }

    [Fact]
    public async Task A_failure_whose_message_is_gone_can_be_discarded()
    {
        var id = await fixture.AddFailureAsync("GONE", "GONE.a");
        await fixture.Postgres.QueryAsync($"""UPDATE "Failures" SET "Subject" = NULL, "Body" = NULL WHERE "Id" = {id}""");

        (await List.DiscardAsync(id)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await List.OpenAsync(id)).Failure.Status.ShouldBe("discarded");
    }

    [Fact]
    public async Task Someone_who_has_not_seen_the_latest_change_is_told_and_overwrites_nothing()
    {
        var id = await fixture.AddFailureAsync("STALE", "STALE.a");
        await List.DiscardAsync(id);
        await List.ReopenAsync(id);

        AssertChangedMeanwhile(await List.DiscardAsync(id, version: 0));
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("open");

        await List.DiscardAsync(id);
        AssertChangedMeanwhile(await List.ReopenAsync(id, version: 1));
        (await List.OpenAsync(id)).Failure.Status.ShouldBe("discarded");
    }

    [Fact]
    public async Task Of_requests_at_the_same_moment_one_succeeds()
    {
        var id = await fixture.AddFailureAsync("ONCE", "ONCE.a");

        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => List.DiscardAsync(id, version: 0)));

        answers.Select(answer => answer.Status).Order().ShouldBe(
            [HttpStatusCode.NoContent, .. Enumerable.Repeat(HttpStatusCode.Conflict, 9)]);
        (await ReadAuditAsync(id)).ShouldBe("operator|Discard|Succeeded");
    }

    [Fact]
    public async Task A_replayed_failure_can_be_neither_discarded_nor_reopened()
    {
        var id = await fixture.AddFailureAsync("REPLAYED", "REPLAYED.a");
        await fixture.Postgres.QueryAsync($"""UPDATE "Failures" SET "Status" = 'Replayed' WHERE "Id" = {id}""");

        (await List.DiscardAsync(id)).Status.ShouldBe(HttpStatusCode.Conflict);
        (await List.ReopenAsync(id)).Status.ShouldBe(HttpStatusCode.Conflict);

        await AssertUntouchedAsync(id, "replayed");
    }

    [Fact]
    public async Task A_failure_past_its_time_is_not_found()
    {
        var id = await fixture.AddFailureAsync("OLD", "OLD.a", age: "31 days");

        (await List.DiscardAsync(id, version: 0)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_change_that_cannot_be_recorded_does_not_happen()
    {
        var opened = await fixture.AddFailureAsync("UNRECORDED", "UNRECORDED.a");
        var discarded = await fixture.AddFailureAsync("UNRECORDED", "UNRECORDED.b");
        await List.DiscardAsync(discarded);
        await fixture.Postgres.QueryAsync(
            $"""
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'The disk is full'; END $$;
            CREATE TRIGGER fail BEFORE INSERT ON "AuditEntries" FOR EACH ROW
                WHEN (NEW."FailureId" IN ({opened}, {discarded})) EXECUTE FUNCTION fail();
            """);

        (await List.DiscardAsync(opened)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await List.ReopenAsync(discarded)).Status.ShouldBe(HttpStatusCode.ServiceUnavailable);

        (await List.OpenAsync(opened)).Failure.Status.ShouldBe("open");
        (await List.OpenAsync(discarded)).Failure.Status.ShouldBe("discarded");
    }

    [Fact]
    public async Task A_Viewer_and_someone_without_a_session_are_refused()
    {
        var id = await fixture.AddFailureAsync("ROLES", "ROLES.a");
        using var viewer = new Browser(fixture.App);
        await SignInAsAsync(viewer, "viewer", "Viewer");
        using var stranger = new Browser(fixture.App);

        (await new FailureList(viewer).DiscardAsync(id, version: 0)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await new FailureList(viewer).ReopenAsync(id, version: 0)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await new FailureList(stranger).DiscardAsync(id, version: 0)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await new FailureList(stranger).ReopenAsync(id, version: 0)).Status.ShouldBe(HttpStatusCode.Unauthorized);

        await AssertUntouchedAsync(id, "open");
    }

    private async Task<string> DescribeOnlyMessageAsync(string stream)
    {
        var message = (await _services.ReadAllAsync(stream)).ShouldHaveSingleItem();
        return $"{message.Seq} {message.Time} {message.Subject} {message.Hdrs} {Convert.ToHexString(message.Data.Span)}";
    }

    private async Task SignInAsAsync(Browser browser, string username, string role)
    {
        if (await fixture.Postgres.QueryAsync($"""SELECT count(*) FROM "Users" WHERE "Username" = '{username}'""") == "0")
        {
            await fixture.AddUserAsync(username, role);
        }

        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    private static void AssertChangedMeanwhile(Answer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.Conflict);
        answer.Detail.ShouldNotBeNull().ShouldContain("since you opened it");
    }

    private async Task AssertUntouchedAsync(long id, string status)
    {
        (await List.OpenAsync(id)).Failure.Status.ShouldBe(status);
        (await ReadAuditAsync(id)).ShouldBeEmpty();
    }

    private Task<string> ReadAuditAsync(long id) =>
        fixture.Postgres.QueryAsync(
            $"""
            SELECT concat_ws('|', "Username", "Action", "Result", "Detail")
            FROM "AuditEntries" WHERE "FailureId" = {id} ORDER BY "Id"
            """);
}
