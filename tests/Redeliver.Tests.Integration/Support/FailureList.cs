using System.Diagnostics;
using System.Net;
using System.Text.Json;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Reads the list of failures as the page does.</summary>
public sealed class FailureList(Browser browser)
{
    /// <summary>How soon a failure must be in the list after NATS announces it.</summary>
    public static readonly TimeSpan TimeToAppear = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a failure can take after a server or the app stopped part way: NATS first waits 10 seconds for an
    /// acknowledgement, and the servers need time to return.
    /// </summary>
    public static readonly TimeSpan TimeToRecover = TimeSpan.FromSeconds(30);

    public async Task<ReportedFailures> ReadAsync(string query = "")
    {
        var answer = await browser.SendAsync(HttpMethod.Get, $"/api/failures{query}");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<ReportedFailures>(answer.Body, JsonSerializerOptions.Web)!;
    }

    /// <summary>Asks what has changed since the list was loaded, as the page does every few seconds.</summary>
    public async Task<ReportedChanges> ReadChangesAsync(string query)
    {
        var answer = await browser.SendAsync(HttpMethod.Get, $"/api/failures/changes{query}");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<ReportedChanges>(answer.Body, JsonSerializerOptions.Web)!;
    }

    public async Task<IReadOnlyList<ReportedCount>> ReadCountsAsync()
    {
        var answer = await browser.SendAsync(HttpMethod.Get, "/api/failures/counts");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<IReadOnlyList<ReportedCount>>(answer.Body, JsonSerializerOptions.Web)!;
    }

    public async Task<OpenedFailure> OpenAsync(long id)
    {
        var answer = await browser.SendAsync(HttpMethod.Get, $"/api/failures/{id}");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<OpenedFailure>(answer.Body, JsonSerializerOptions.Web)!;
    }

    public async Task<IReadOnlyList<ReportedReceiver>> ReadReceiversAsync(long id)
    {
        var answer = await browser.SendAsync(HttpMethod.Get, $"/api/failures/{id}/receivers");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<IReadOnlyList<ReportedReceiver>>(answer.Body, JsonSerializerOptions.Web)!;
    }

    /// <summary>Replays the failure as it is now, as someone who has just opened it does.</summary>
    public async Task<Answer> ReplayAsync(long id) => await ReplayAsync(id, (await OpenAsync(id)).Failure.Version);

    /// <summary>Replays the failure as someone does who opened it when it had this version.</summary>
    public Task<Answer> ReplayAsync(long id, int version) =>
        browser.SendAsync(HttpMethod.Post, $"/api/failures/{id}/replay", new { version });

    /// <summary>Discards the failure as it is now, as someone who has just opened it does.</summary>
    public async Task<Answer> DiscardAsync(long id, string? reason = null) =>
        await DiscardAsync(id, (await OpenAsync(id)).Failure.Version, reason);

    /// <summary>Discards the failure as someone does who opened it when it had this version.</summary>
    public Task<Answer> DiscardAsync(long id, int version, string? reason = null) =>
        browser.SendAsync(HttpMethod.Post, $"/api/failures/{id}/discard", new { version, reason });

    /// <summary>Reopens the failure as it is now, as someone who has just opened it does.</summary>
    public async Task<Answer> ReopenAsync(long id) => await ReopenAsync(id, (await OpenAsync(id)).Failure.Version);

    /// <summary>Reopens the failure as someone does who opened it when it had this version.</summary>
    public Task<Answer> ReopenAsync(long id, int version) =>
        browser.SendAsync(HttpMethod.Post, $"/api/failures/{id}/reopen", new { version });

    /// <summary>Asks again until the answer is wanted or the time has passed. Returns the last one, to assert on.</summary>
    public async Task<ReportedFailures> WaitForAsync(Func<ReportedFailures, bool> isWanted, TimeSpan time)
    {
        var waited = Stopwatch.StartNew();
        var answer = await ReadIfAvailableAsync();
        while ((answer is null || !isWanted(answer)) && waited.Elapsed < time)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            answer = await ReadIfAvailableAsync();
        }

        return answer ?? throw new TimeoutException($"The list couldn't be read within {time.TotalSeconds} seconds.");
    }

    public async Task<IReadOnlyList<ReportedFailure>> WaitForCountAsync(int count, TimeSpan time) =>
        (await WaitForAsync(answer => answer.Failures.Count >= count, time)).Failures;

    public Task<ReportedFailures> WaitForCaptureStateAsync(string state) =>
        WaitForAsync(answer => answer.Capture.State == state, TimeToRecover);

    /// <summary>Returns null while Redeliver can't use its database.</summary>
    private async Task<ReportedFailures?> ReadIfAvailableAsync()
    {
        var answer = await browser.SendAsync(HttpMethod.Get, "/api/failures");
        answer.Status.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable);
        return answer.Status == HttpStatusCode.OK
            ? JsonSerializer.Deserialize<ReportedFailures>(answer.Body, JsonSerializerOptions.Web)
            : null;
    }
}

public sealed record ReportedFailures(
    ReportedCapture Capture, IReadOnlyList<ReportedFailure> Failures, bool HasOlder, int Count, long LastId);

public sealed record ReportedChanges(ReportedCapture Capture, int Count, int New);

public sealed record ReportedCount(string Stream, string Consumer, int Count);

public sealed record ReportedCapture(string State, string? Stream);

public sealed record ReportedFailure(
    long Id,
    string Kind,
    string Stream,
    string Consumer,
    long Sequence,
    long Deliveries,
    string? Reason,
    DateTimeOffset AnnouncedAt,
    string? Subject,
    bool IsMessageAvailable,
    string Status,
    int Version);

public sealed record OpenedFailure(ReportedFailure Failure, ReportedMessage? Message);

public sealed record ReportedMessage(IReadOnlyList<ReportedHeader> Headers, ReportedBody Body);

public sealed record ReportedHeader(string Name, string Value);

public sealed record ReportedBody(long Size, string Format, string Text, bool IsCut);

public sealed record ReportedReceiver(string Stream, IReadOnlyList<string> Consumers)
{
    /// <summary>Lets the assertions compare consumers and name them.</summary>
    public override string ToString() => $"{Stream}: {string.Join(", ", Consumers)}";
}
