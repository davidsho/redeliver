using System.Net;
using System.Text.Json;

using Shouldly;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Reads the audit log as the page does, for whoever is signed in to the browser.</summary>
public sealed class AuditLog(Browser browser)
{
    public async Task<ReportedAudit> ReadAsync(string query = "")
    {
        var answer = await browser.SendAsync(HttpMethod.Get, $"/api/audit{query}");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<ReportedAudit>(answer.Body, JsonSerializerOptions.Web)!;
    }
}

public sealed record ReportedAudit(IReadOnlyList<ReportedEntry> Entries, bool HasOlder);

public sealed record ReportedEntry(
    long Id,
    DateTimeOffset At,
    string Action,
    string? Username,
    bool UsesSingleSignOn,
    string? AffectedUsername,
    long? FailureId,
    bool IsFailureKept,
    long? BulkReplayId,
    bool IsBulkReplayKept,
    string? OriginalStream,
    long? OriginalSequence,
    string? Subject,
    string Result,
    string? Detail);
