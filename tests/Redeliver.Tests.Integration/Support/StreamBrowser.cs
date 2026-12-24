using System.Net;
using System.Text.Json;

using Shouldly;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Reads streams and their messages as the page does.</summary>
public sealed class StreamBrowser(Browser browser)
{
    public Task<IReadOnlyList<ReportedStreamSummary>> ListAsync() => ReadAsync<IReadOnlyList<ReportedStreamSummary>>("/api/streams");

    public Task<ReportedStreamSummary> FindAsync(string stream) => ReadAsync<ReportedStreamSummary>($"/api/streams/{stream}");

    public Task<ReportedPage> ReadPageAsync(string stream, string query = "") =>
        ReadAsync<ReportedPage>($"/api/streams/{stream}/messages{query}");

    public Task<ReportedStreamMessage> OpenAsync(string stream, long sequence) =>
        ReadAsync<ReportedStreamMessage>($"/api/streams/{stream}/messages/{sequence}");

    public Task<Answer> AskAsync(string path) => browser.SendAsync(HttpMethod.Get, path);

    private async Task<T> ReadAsync<T>(string path)
    {
        var answer = await AskAsync(path);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<T>(answer.Body, JsonSerializerOptions.Web)!;
    }
}

public sealed record ReportedStreamSummary(string Name, long Messages);

public sealed record ReportedPage(
    ReportedStreamSummary Stream, IReadOnlyList<ReportedListedMessage> Messages, long? Target, bool HasNewer, bool HasOlder)
{
    public IEnumerable<long> Sequences => Messages.Select(message => message.Sequence);
}

public sealed record ReportedListedMessage(long Sequence, string Subject, DateTimeOffset StoredAt, long Size);

public sealed record ReportedStreamMessage(ReportedListedMessage Message, ReportedMessage Content);
