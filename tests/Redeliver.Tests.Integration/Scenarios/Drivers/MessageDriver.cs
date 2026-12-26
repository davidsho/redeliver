using System.Net;
using System.Text.Json;

using Redeliver.Tests.Integration.Support;

using Shouldly;

namespace Redeliver.Tests.Integration.Scenarios.Drivers;

/// <summary>Reads streams and their messages as a signed-in Viewer.</summary>
public sealed class MessageDriver(RedeliverApp app, PostgresDatabase postgres) : IDisposable
{
    private readonly Browser _browser = new(app);

    private string? _stream;
    private Answer? _answer;

    private StreamBrowser Streams => new(_browser);

    private Answer Answer =>
        _answer ?? throw new InvalidOperationException("No earlier step in the scenario asked for messages.");

    private ReportedPage Page
    {
        get
        {
            Answer.Status.ShouldBe(HttpStatusCode.OK, Answer.Body);
            return JsonSerializer.Deserialize<ReportedPage>(Answer.Body, JsonSerializerOptions.Web)!;
        }
    }

    /// <summary>Signs in, creating the account the first time.</summary>
    public async Task RequireViewerAsync()
    {
        (await app.WaitForDatabaseStateAsync("connected")).State
            .ShouldBe("connected", "Precondition failed: Redeliver should be connected to PostgreSQL");
        await _browser.SetUpAsync(await app.ReadSetupCodeAsync(), AppWithAdmin.Admin, AppWithAdmin.Password);
        await postgres.QueryAsync("""UPDATE "Users" SET "Role" = 'Viewer' """);
        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Read("role")
            .ShouldBe("viewer", "Precondition failed: the Viewer should be signed in");
    }

    public async Task OpenAsync(string stream, string query = "")
    {
        _stream = stream;
        _answer = await Streams.AskAsync($"/api/streams/{stream}/messages{query}");
    }

    public void RequireOpened() =>
        Page.Messages.ShouldNotBeEmpty("Precondition failed: the stream's messages should be shown");

    public Task JumpToAsync(string stream, long sequence) => OpenAsync(stream, $"?at={sequence}");

    public async Task JumpToTimeOfAsync(string stream, long sequence)
    {
        var storedAt = (await Streams.OpenAsync(stream, sequence)).Message.StoredAt;
        await OpenAsync(stream, $"?time={Uri.EscapeDataString(storedAt.ToString("O"))}");
    }

    public Task FilterAsync(string stream, string subject) =>
        OpenAsync(stream, $"?subject={Uri.EscapeDataString(subject)}");

    public Task GoToOlderAsync() => OpenAsync(_stream!, $"?before={Page.Sequences.Last()}");

    public Task GoToNewerAsync() => OpenAsync(_stream!, $"?after={Page.Sequences.First()}");

    public async Task ReadEverythingAsync(string stream)
    {
        await Streams.ListAsync();
        await Streams.FindAsync(stream);
        var page = await Streams.ReadPageAsync(stream, $"?subject={stream}.*");
        page.Messages.ShouldNotBeEmpty();
        foreach (var sequence in page.Sequences)
        {
            await Streams.ReadPageAsync(stream, $"?at={sequence}");
            await Streams.ReadPageAsync(stream, $"?before={sequence}");
            await Streams.OpenAsync(stream, sequence);
            (await Streams.AskAsync($"/api/streams/{stream}/messages/{sequence}/body")).Status.ShouldBe(HttpStatusCode.OK);
        }
    }

    public async Task AssertListedAsync(string stream, long messages) =>
        (await Streams.ListAsync()).ShouldContain(new ReportedStreamSummary(stream, messages));

    public void AssertShows(int newest, int oldest) =>
        Page.Sequences.ShouldBe(
            Enumerable.Range(oldest, newest - oldest + 1).Reverse().Select(sequence => (long)sequence));

    public void AssertIsAt(long sequence)
    {
        Page.Target.ShouldBe(sequence);
        Page.Sequences.ShouldContain(sequence);
    }

    public void AssertShowsOnly(string subject) => Page.Messages.ShouldHaveSingleItem().Subject.ShouldBe(subject);

    public void AssertEmpty(string stream) => Page.Stream.ShouldBe(new ReportedStreamSummary(stream, 0));

    public void AssertNoStream(string stream)
    {
        Answer.Status.ShouldBe(HttpStatusCode.NotFound);
        Answer.Detail.ShouldBe($"There is no stream {stream}. It may have been deleted.");
    }

    public async Task AssertNotListedAsync(string stream) =>
        (await Streams.ListAsync()).Select(listed => listed.Name).ShouldNotContain(stream);

    public async Task AssertCannotOpenAsync(string stream)
    {
        foreach (var path in new[] { "", "/messages", "/messages/1", "/messages/1/body" })
        {
            _answer = await Streams.AskAsync($"/api/streams/{stream}{path}");
            AssertNoStream(stream);
        }
    }

    public void Dispose() => _browser.Dispose();
}
