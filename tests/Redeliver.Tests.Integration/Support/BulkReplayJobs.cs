using System.Diagnostics;
using System.Net;
using System.Text.Json;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Starts and follows bulk replays as the page does, for whoever is signed in to the browser.</summary>
public sealed class BulkReplayJobs(Browser browser)
{
    /// <summary>How soon the page must show a change.</summary>
    private static readonly TimeSpan TimeToShow = TimeSpan.FromSeconds(5);

    /// <summary>Generous, because many other tests run at the same time. A test that passes doesn't wait for it.</summary>
    private static readonly TimeSpan TimeToEnd = TimeSpan.FromSeconds(30);

    public Task<Answer> AskPreviewAsync(string filter) =>
        browser.SendAsync(HttpMethod.Get, $"/api/bulk-replays/preview{filter}");

    public async Task<ReportedPreview> PreviewAsync(string filter)
    {
        var answer = await AskPreviewAsync(filter);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<ReportedPreview>(answer.Body, JsonSerializerOptions.Web)!;
    }

    /// <summary>Asks to replay what the preview showed.</summary>
    public Task<Answer> AskToStartAsync(string filter, ReportedPreview seen, int rate) =>
        browser.SendAsync(HttpMethod.Post, $"/api/bulk-replays{filter}", new { rate, seen.LastId, seen.LastAuditId });

    /// <summary>Starts replaying what matches now, and returns the job's ID.</summary>
    public async Task<long> StartAsync(string filter, int rate = 50)
    {
        var answer = await AskToStartAsync(filter, await PreviewAsync(filter), rate);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<StartedJob>(answer.Body, JsonSerializerOptions.Web)!.Id;
    }

    public Task<Answer> AskAsync(long id) => browser.SendAsync(HttpMethod.Get, $"/api/bulk-replays/{id}");

    public async Task<ReportedJob> ReadAsync(long id, int after = 0)
    {
        var answer = await browser.SendAsync(HttpMethod.Get, $"/api/bulk-replays/{id}?after={after}");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<ReportedJob>(answer.Body, JsonSerializerOptions.Web)!;
    }

    public async Task<ReportedJobPage> ListAsync(string query = "")
    {
        var answer = await browser.SendAsync(HttpMethod.Get, $"/api/bulk-replays{query}");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<ReportedJobPage>(answer.Body, JsonSerializerOptions.Web)!;
    }

    public Task<Answer> CancelAsync(long id) => browser.SendAsync(HttpMethod.Post, $"/api/bulk-replays/{id}/cancel");

    public Task<Answer> ResumeAsync(long id) => browser.SendAsync(HttpMethod.Post, $"/api/bulk-replays/{id}/resume");

    /// <summary>Waits until it has sent this many, and fails if the page couldn't show that in time.</summary>
    public Task<ReportedJob> WaitUntilSentAsync(long id, int count) =>
        WaitAsync(id, job => job.Sent >= count, TimeToShow);

    public Task<ReportedJob> WaitUntilEndedAsync(long id) => WaitAsync(id, job => job.State != "running", TimeToEnd);

    private async Task<ReportedJob> WaitAsync(long id, Func<ReportedJob, bool> isWanted, TimeSpan time)
    {
        var waited = Stopwatch.StartNew();
        var job = await ReadAsync(id);
        while (!isWanted(job))
        {
            waited.Elapsed.ShouldBeLessThan(time, $"The job is still {job}");
            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
            job = await ReadAsync(id);
        }

        return job;
    }

    private sealed record StartedJob(long Id);
}

public sealed record ReportedPreview(
    int Count,
    int Unavailable,
    int WillFail,
    int MaybeStored,
    long LastId,
    long LastAuditId,
    IReadOnlyList<ReportedReceiver> Receivers);

public sealed record ReportedJobPage(IReadOnlyList<ReportedListedJob> BulkReplays, bool HasOlder);

public sealed record ReportedListedJob(long Id, string Username, DateTimeOffset StartedAt, string State, int Total);

public sealed record ReportedJob(
    long Id,
    string Username,
    DateTimeOffset StartedAt,
    string? ResumedBy,
    DateTimeOffset? ResumedAt,
    DateTimeOffset? EndedAt,
    int Rate,
    ReportedChoice Filter,
    string State,
    string? Problem,
    int Total,
    int Sent,
    int Failed,
    int Skipped,
    int Remaining,
    IReadOnlyList<ReportedItem> Items,
    bool HasMore)
{
    /// <summary>Lets the assertions compare all four at once.</summary>
    public (int Sent, int Failed, int Skipped, int Remaining) Counts => (Sent, Failed, Skipped, Remaining);
}

public sealed record ReportedChoice(
    string? Stream, string? Consumer, string? Subject, DateTimeOffset? From, DateTimeOffset? Until);

public sealed record ReportedItem(
    int Position, long FailureId, bool IsFailureKept, string? Subject, string Outcome, string? Detail);
