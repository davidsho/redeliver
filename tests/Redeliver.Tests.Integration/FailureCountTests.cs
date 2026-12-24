using System.Diagnostics;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>How many open failures each consumer has. They are stored directly, to control every value.</summary>
public sealed class FailureCountTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    private readonly Browser _browser = new(fixture.App);

    private FailureList List => new(_browser);

    public async ValueTask InitializeAsync()
    {
        await fixture.Postgres.QueryAsync("""TRUNCATE "Failures"; DELETE FROM "Users" WHERE "Username" = 'viewer' """);
        await fixture.AddUserAsync("viewer", "Viewer");
        await _browser.SignInAsync("viewer", AppWithAdmin.Password);
    }

    public ValueTask DisposeAsync()
    {
        _browser.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Counts_open_failures_that_are_still_kept_for_each_consumer_of_each_stream()
    {
        await InsertAsync("ORDERS", "billing", "Open", count: 3);
        await InsertAsync("ORDERS", "shipping", "Open", count: 1);
        await InsertAsync("PAYMENTS", "billing", "Open", count: 2);
        // Dealt with, or past their time but not deleted yet.
        await InsertAsync("ORDERS", "billing", "Replayed", count: 4);
        await InsertAsync("JOBS", "worker", "Discarded", count: 1);
        await InsertAsync("ORDERS", "billing", "Open", count: 5, daysAgo: 30);
        await InsertAsync("REPORTS", "archiver", "Open", count: 1, daysAgo: 30);

        var counts = await List.ReadCountsAsync();

        counts.ShouldBe(
            [new("ORDERS", "billing", 3), new("ORDERS", "shipping", 1), new("PAYMENTS", "billing", 2)],
            ignoreOrder: true);
        foreach (var (stream, consumer, count) in counts)
        {
            (await List.ReadAsync($"?stream={stream}&consumer={consumer}&status=open")).Count.ShouldBe(count);
        }
    }

    [Fact]
    public async Task There_are_no_counts_without_failures() => (await List.ReadCountsAsync()).ShouldBeEmpty();

    [Fact]
    public async Task With_10000_failures_across_200_consumers_the_counts_arrive_within_2_seconds()
    {
        // The bodies are the largest that PostgreSQL keeps next to the rest.
        await fixture.Postgres.QueryAsync(
            """
            INSERT INTO "Failures"
                ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Body")
            SELECT gen_random_uuid(), 'Terminated', 'STREAM_' || n % 20, 'consumer-' || n % 200, n, 1,
                now() - n * interval '1 minute', convert_to(repeat('a', 1800), 'UTF8')
            FROM generate_series(1, 10000) n
            """);

        var waited = Stopwatch.StartNew();
        var counts = await List.ReadCountsAsync();

        waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));
        counts.Count.ShouldBe(200);
        counts.ShouldAllBe(each => each.Count == 50);
    }

    private async Task InsertAsync(string stream, string consumer, string status, int count, int daysAgo = 0) =>
        await fixture.Postgres.QueryAsync(
            $"""
            INSERT INTO "Failures"
                ("AnnouncementId", "Kind", "Stream", "Consumer", "Sequence", "Deliveries", "AnnouncedAt", "Status")
            SELECT gen_random_uuid(), 'Terminated', '{stream}', '{consumer}', n, 1, now() - interval '{daysAgo} days',
                '{status}'
            FROM generate_series(1, {count}) n
            """);
}
