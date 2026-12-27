using System.Net;
using System.Text.Json;

using Shouldly;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Edits a message or writes a new one, and sends it as the page does.</summary>
public sealed class EditForm(Browser browser)
{
    public const string OfNewMessage = "/api/new-message";

    public static string OfFailure(long id) => $"/api/failures/{id}";

    public static string OfMessage(string stream, long sequence) => $"/api/streams/{stream}/messages/{sequence}";

    public async Task<ReportedDraft> StartAsync(string original)
    {
        var answer = await browser.SendAsync(HttpMethod.Get, $"{original}/draft");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<ReportedDraft>(answer.Body, JsonSerializerOptions.Web)!;
    }

    /// <summary>Sends a copy of the failure's message as someone does who opened it when it had this version.</summary>
    public Task<Answer> SendFromFailureAsync(long id, object message, int version = 0) =>
        browser.SendAsync(HttpMethod.Post, $"{OfFailure(id)}/edited-copy", new { version, message });

    /// <summary>Sends a copy of the message as it is in the stream now.</summary>
    public async Task<Answer> SendFromStreamAsync(string stream, long sequence, object message)
    {
        var storedAt = (await new StreamBrowser(browser).OpenAsync(stream, sequence)).Message.StoredAt;
        return await SendFromStreamAsync(stream, sequence, storedAt, message);
    }

    public Task<Answer> SendFromStreamAsync(string stream, long sequence, DateTimeOffset storedAt, object message) =>
        browser.SendAsync(HttpMethod.Post, $"{OfMessage(stream, sequence)}/edited-copy", new { storedAt, message });

    public Task<Answer> SendNewAsync(object message) => browser.SendAsync(HttpMethod.Post, OfNewMessage, message);

    public Task<Answer> FindReceiversAsync(string subject) =>
        browser.SendAsync(HttpMethod.Get, $"/api/receivers?subject={Uri.EscapeDataString(subject)}");
}

public sealed record ReportedDraft(
    string Subject, IReadOnlyList<ReportedHeader> Headers, ReportedDraftBody Body, IReadOnlyList<string> AllowedSubjects);

public sealed record ReportedDraftBody(long Size, string? Text);
