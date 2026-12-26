using System.Diagnostics;
using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Which failures each filter finds. They are stored directly, to control every value.</summary>
public sealed class FailureFilterTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private readonly Browser _browser = new(fixture.App);

    private FailureList List => new(_browser);

    public async ValueTask InitializeAsync()
    {
        await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password);
        await fixture.Postgres.QueryAsync("""TRUNCATE "Failures" """);
        // Capture starts a moment after the app, and some tests compare its state before and after a change.
        (await List.WaitForCaptureStateAsync("running")).Capture.State.ShouldBe("running");
    }

    public ValueTask DisposeAsync()
    {
        _browser.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("stream=ORDERS", "1 2 3")]
    [InlineData("consumer=billing", "1 2 4")]
    [InlineData("subject=orders.eu.created", "1")]
    [InlineData("status=open", "1 2 4")]
    [InlineData("status=replayed", "3")]
    [InlineData("status=discarded", "5")]
    [InlineData("status=any", "1 2 3 4 5")]
    [InlineData("from=2_HOURS_AGO", "1 2")]
    [InlineData("until=2_HOURS_AGO", "3 4 5")]
    [InlineData("from=4_HOURS_AGO&until=2_HOURS_AGO", "3 4")]
    [InlineData("stream=ORDERS&consumer=billing&subject=orders.*.created&from=2_HOURS_AGO&until=NOW&status=open", "1")]
    [InlineData("stream=ORDERS&consumer=worker&status=open", "")]
    [InlineData("stream=orders", "")]
    [InlineData("stream=", "1 2 3 4 5")]
    public async Task Filters_find_the_right_failures_alone_and_together(string filter, string expected)
    {
        await InsertAsync(1, "ORDERS", "billing", "orders.eu.created", "Open", hoursAgo: 1);
        await InsertAsync(2, "ORDERS", "billing", "orders.eu.paid", "Open", hoursAgo: 2);
        await InsertAsync(3, "ORDERS", "shipping", "orders.us.created", "Replayed", hoursAgo: 3);
        await InsertAsync(4, "PAYMENTS", "billing", "payments.taken", "Open", hoursAgo: 4);
        await InsertAsync(5, "JOBS", "worker", subject: null, "Discarded", hoursAgo: 5);

        await AssertFindsAsync(WithTimes(filter), expected);
    }

    [Theory]
    [InlineData("orders.eu.created", "1")]
    [InlineData("orders.*.created", "1 2")]
    [InlineData("orders.*", "3")]
    [InlineData("*.*.created", "1 2 5")]
    [InlineData("orders.>", "1 2 3 4")]
    [InlineData("orders.*.>", "1 2 4")]
    [InlineData(">", "1 2 3 4 5 6 7 8")]
    [InlineData("*", "6 7")]
    [InlineData("orders", "6")]
    // Only a whole part of a subject is a wildcard, and ">" only at the end.
    [InlineData("order*", "")]
    [InlineData("orders.>.created", "")]
    // Nothing else has a special meaning.
    [InlineData("orders.(eu|us).created", "")]
    [InlineData("a+b(c)[d]^$|?\\", "7")]
    [InlineData("a_b.%", "8")]
    [InlineData("ordersXeu.created", "")]
    public async Task A_subject_filter_accepts_NATS_wildcards(string subject, string expected)
    {
        string[] subjects =
        [
            "orders.eu.created", "orders.us.created", "orders.created", "orders.eu.paid.late", "invoices.eu.created",
            "orders", "a+b(c)[d]^$|?\\", "a_b.%"
        ];
        foreach (var (index, stored) in subjects.Index())
        {
            await InsertAsync(index + 1, "ANY", "consumer", stored, "Open", hoursAgo: index + 1);
        }

        await AssertFindsAsync($"subject={Uri.EscapeDataString(subject)}", expected);
    }

    [Fact]
    public async Task A_time_can_be_given_in_any_time_zone()
    {
        await InsertAsync(1, "ORDERS", "billing", "orders.created", "Open", hoursAgo: 1);
        var from = DateTimeOffset.UtcNow.AddHours(-2).ToOffset(TimeSpan.FromHours(5));

        await AssertFindsAsync($"from={Uri.EscapeDataString(from.ToString("O"))}", "1");
    }

    [Theory]
    [InlineData("stream=a%00b")]
    [InlineData("consumer=a%00b")]
    [InlineData("subject=a%00b")]
    [InlineData("status=lost")]
    [InlineData("status=5")]
    [InlineData("status=open,replayed")]
    [InlineData("from=yesterday")]
    public async Task A_filter_that_makes_no_sense_is_refused(string filter) =>
        (await _browser.SendAsync(HttpMethod.Get, $"/api/failures?{filter}")).Status
            .ShouldBe(HttpStatusCode.BadRequest);

    [Fact]
    public async Task With_10000_failures_every_filtered_page_arrives_within_2_seconds()
    {
        // One in a hundred is in the stream RARE. The bodies are the largest that PostgreSQL keeps next to the rest.
        await fixture.Postgres.QueryAsync(
            """
            INSERT INTO "Failures"
                ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Subject", "Body")
            SELECT gen_random_uuid(), 'Terminated', CASE WHEN n % 100 = 0 THEN 'RARE' ELSE 'COMMON' END, 'consumer', n, 1,
                now() - n * interval '1 minute', 'orders.' || n || '.created', convert_to(repeat('a', 1800), 'UTF8')
            FROM generate_series(1, 10000) n
            """);

        await AssertArrivesInTimeAsync("stream=RARE", count: 100);
        await AssertArrivesInTimeAsync("subject=orders.*.created", count: 100);
        await AssertArrivesInTimeAsync("subject=orders.10000.>", count: 1);
        await AssertArrivesInTimeAsync("stream=RARE&consumer=consumer&subject=*.*.paid&status=open", count: 0);
    }

    [Fact]
    public async Task Counts_every_failure_that_matches_and_not_only_those_on_the_page()
    {
        await InsertManyAsync(count: 300);

        (await List.ReadAsync("?stream=EVEN")).Count.ShouldBe(150);
        var second = await List.ReadAsync($"?stream=EVEN&before={(await List.ReadAsync("?stream=EVEN")).Failures[^1].Id}");
        second.Failures.Count.ShouldBe(50);
        second.Count.ShouldBe(150);
    }

    [Fact]
    public async Task Changes_count_only_new_failures_that_match()
    {
        await InsertAsync(1, "ORDERS", "billing", "orders.created", "Open", hoursAgo: 1);
        await InsertAsync(2, "PAYMENTS", "billing", "payments.taken", "Open", hoursAgo: 1);
        var loaded = await List.ReadAsync("?stream=ORDERS");

        (await List.ReadChangesAsync($"?stream=ORDERS&after={loaded.LastId}")).ShouldBe(new(loaded.Capture, 1, 0));

        await InsertAsync(3, "PAYMENTS", "billing", "payments.taken", "Open", hoursAgo: 0);
        await InsertAsync(4, "ORDERS", "billing", "orders.created", "Discarded", hoursAgo: 0);
        await InsertAsync(5, "ORDERS", "billing", "orders.created", "Open", hoursAgo: 0);
        // NATS announced it before the ones that are listed, but Redeliver couldn't read its message until now.
        await InsertAsync(6, "ORDERS", "billing", "orders.created", "Open", hoursAgo: 9);

        (await List.ReadChangesAsync($"?stream=ORDERS&status=open&after={loaded.LastId}"))
            .ShouldBe(new(loaded.Capture, 3, 2));
    }

    [Fact]
    public async Task An_empty_list_can_be_asked_for_changes()
    {
        var loaded = await List.ReadAsync();
        loaded.Count.ShouldBe(0);
        (await List.ReadChangesAsync($"?after={loaded.LastId}")).ShouldBe(new(loaded.Capture, 0, 0));
        await InsertAsync(1, "ORDERS", "billing", "orders.created", "Open", hoursAgo: 0);

        (await List.ReadChangesAsync($"?after={loaded.LastId}")).New.ShouldBe(1);
    }

    [Fact]
    public async Task Older_pages_keep_to_the_filter()
    {
        await InsertManyAsync(count: 300);

        var newest = await List.ReadAsync("?stream=EVEN");
        var older = await List.ReadAsync($"?stream=EVEN&before={newest.Failures[^1].Id}");

        newest.HasOlder.ShouldBeTrue();
        older.HasOlder.ShouldBeFalse();
        newest.Failures.Concat(older.Failures).Select(failure => failure.Sequence)
            .ShouldBe(Enumerable.Range(1, 150).Select(n => n * 2L));
    }

    private async Task AssertFindsAsync(string filter, string expected) =>
        string.Join(' ', (await List.ReadAsync($"?{filter}")).Failures.Select(failure => failure.Sequence))
            .ShouldBe(expected);

    private async Task AssertArrivesInTimeAsync(string filter, int count)
    {
        var waited = Stopwatch.StartNew();
        var answer = await List.ReadAsync($"?{filter}");
        waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2), filter);
        answer.Failures.Count.ShouldBe(count);

        waited.Restart();
        await List.ReadChangesAsync($"?{filter}&after={answer.LastId}");
        waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2), $"changes for {filter}");
    }

    /// <summary>Half in the stream EVEN and half in ODD, the newest first.</summary>
    private async Task InsertManyAsync(int count) =>
        await fixture.Postgres.QueryAsync(
            $"""
            INSERT INTO "Failures" ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt")
            SELECT gen_random_uuid(), 'Terminated', CASE WHEN n % 2 = 0 THEN 'EVEN' ELSE 'ODD' END, 'consumer', n, 1,
                now() - n * interval '1 minute'
            FROM generate_series(1, {count}) n
            """);

    /// <summary>Half an hour off, so that no failure is exactly at the limit.</summary>
    private static string WithTimes(string filter) =>
        filter
            .Replace("4_HOURS_AGO", FormatTime(-4.5), StringComparison.Ordinal)
            .Replace("2_HOURS_AGO", FormatTime(-2.5), StringComparison.Ordinal)
            .Replace("NOW", FormatTime(0), StringComparison.Ordinal);

    private static string FormatTime(double hours) =>
        Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(hours).ToString("O"));

    private async Task InsertAsync(
        int sequence, string stream, string consumer, string? subject, string status, int hoursAgo) =>
        await fixture.Postgres.QueryAsync(
            $"""
            INSERT INTO "Failures"
                ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Subject", "Status")
            VALUES (gen_random_uuid(), 'Terminated', '{stream}', '{consumer}', {sequence}, 1,
                now() - interval '{hoursAgo} hours', {(subject is null ? "NULL" : $"'{subject}'")}, '{status}')
            """);
}
