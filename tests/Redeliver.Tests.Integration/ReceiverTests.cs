using System.Net;

using NATS.Client.JetStream.Models;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Who would receive a failure's message if it were sent again, checked against what NATS itself does. The tests share
/// one app, so each uses streams and subjects of its own.
/// </summary>
public sealed class ReceiverTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>, IAsyncLifetime
{
    /// <summary>NATS returns at most this many streams or consumers at a time.</summary>
    private const int PageSize = 256;

    private readonly Services _services = new(fixture.App.Nats);
    private readonly Browser _browser = new(fixture.App);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task Lists_the_streams_that_store_the_subject_and_only_the_consumers_whose_filter_matches()
    {
        await _services.CreateStreamAsync("ORDERS");
        await _services.CreateStreamAsync("OTHER");
        await _services.AddConsumerAsync("ORDERS", "all");
        await _services.AddConsumerAsync("ORDERS", "eu", filters: "ORDERS.eu.>");
        await _services.AddConsumerAsync("ORDERS", "us", filters: "ORDERS.us.>");
        await _services.AddConsumerAsync("ORDERS", "new", filters: ["ORDERS.us.*", "ORDERS.*.new"]);
        await _services.AddConsumerAsync("ORDERS", "short", filters: "ORDERS.eu");
        await _services.AddConsumerAsync("OTHER", "all");

        await AssertReceiversAsync("ORDERS.eu.new", "ORDERS: all, eu, new");
    }

    [Fact]
    public async Task A_stream_without_a_matching_consumer_is_still_listed()
    {
        await _services.CreateStreamAsync("QUIET");

        await AssertReceiversAsync("QUIET.a", "QUIET: ");
    }

    [Fact]
    public async Task Lists_nobody_if_no_stream_stores_the_subject() => await AssertReceiversAsync("nowhere.a");

    [Fact]
    public async Task A_sealed_stream_is_not_listed_because_NATS_stores_nothing_more_in_it()
    {
        await _services.CreateStreamAsync("SEALED");
        await _services.JetStream.UpdateStreamAsync(
            new StreamConfig("SEALED", ["SEALED.>"]) { Sealed = true }, Cancellation);

        await AssertReceiversAsync("SEALED.a");
    }

    [Fact]
    public async Task Lists_streams_that_copy_through_two_levels_with_filters_and_renamed_subjects()
    {
        await _services.CreateStreamAsync("TWO");
        await CreateCopyAsync("TWO_EU", From("TWO", ("TWO.eu.*", "copied.{{wildcard(1)}}")));
        await CreateCopyAsync("TWO_US", From("TWO", filter: "TWO.us.>"));
        await _services.CreateStreamAsync(new StreamConfig { Name = "TWO_MIRROR", Mirror = From("TWO_EU") });
        await CreateCopyAsync("TWO_LATE", From("TWO_EU", filter: "copied.late"));
        await _services.AddConsumerAsync("TWO_EU", "old-name", filters: "TWO.>");
        await _services.AddConsumerAsync("TWO_EU", "new-name", filters: "copied.>");
        await _services.AddConsumerAsync("TWO_US", "us");
        await _services.AddConsumerAsync("TWO_MIRROR", "mirrored", filters: "copied.new");
        await _services.AddConsumerAsync("TWO_LATE", "late");

        await AssertReceiversAsync("TWO.eu.new", "TWO: ", "TWO_EU: new-name", "TWO_MIRROR: mirrored");
    }

    /// <summary>Finds the subject NATS really stores, then checks that a consumer of exactly that is listed.</summary>
    [Theory]
    [InlineData("R1", "R1.*.*", "x.$2.$1")]
    [InlineData("R2", "R2.*.>", "x.{{ Wildcard( 1 ) }}.y.>")]
    [InlineData("R3", "R3.>", "x.>")]
    [InlineData("R4", ">", "x.>")]
    [InlineData("R5", "R5.a.b", "x")]
    [InlineData("R6", "R6.a.b", "")]
    [InlineData("R7", "R7.*.*", "x.{{partition(1000,2,1)}}.{{wildcard(1)}}")]
    [InlineData("R8", "R8.>", "{{partition(1000)}}.>")]
    [InlineData("R9", "R9.>", "{{partition(0)}}.>")]
    public async Task Renames_subjects_as_NATS_does(string stream, string from, string to)
    {
        var copy = $"{stream}_COPY";
        await _services.CreateStreamAsync(stream);
        await CreateCopyAsync(copy, From(stream, (from, to)));
        await _services.PublishAsync($"{stream}.a.b", [1]);
        await _services.AddConsumerAsync(copy, "exact", filters: await ReadStoredSubjectAsync(copy));

        await AssertReceiversAsync($"{stream}.a.b", $"{stream}: ", $"{copy}: exact");
    }

    [Fact]
    public async Task A_stream_that_renames_what_it_stores_does_so_after_the_copy_was_renamed()
    {
        await _services.CreateStreamAsync(
            new StreamConfig("OWN", ["OWN.>"]) { SubjectTransform = Rename("OWN.>", "own.>") });
        await _services.CreateStreamAsync(new StreamConfig
        {
            Name = "OWN_COPY",
            Sources = [From("OWN", ("own.*", "first.$1"))],
            SubjectTransform = Rename("first.*", "second.$1")
        });
        await _services.PublishAsync("OWN.a", [1]);
        (await ReadStoredSubjectAsync("OWN_COPY")).ShouldBe("second.a");
        await _services.AddConsumerAsync("OWN", "renamed", filters: "own.a");
        await _services.AddConsumerAsync("OWN_COPY", "first", filters: "first.a");
        await _services.AddConsumerAsync("OWN_COPY", "second", filters: "second.a");

        await AssertReceiversAsync("OWN.a", "OWN: renamed", "OWN_COPY: second");
    }

    [Fact]
    public async Task A_rename_that_cannot_be_worked_out_is_an_error_and_not_a_shorter_list()
    {
        await _services.CreateStreamAsync("RANDOM");
        await CreateCopyAsync("RANDOM_COPY", From("RANDOM", ("RANDOM.*", "x.{{random(10)}}.$1")));

        var answer = await AskAsync("RANDOM.a");

        answer.Status.ShouldBe(HttpStatusCode.NotImplemented);
        answer.Detail.ShouldNotBeNull().ShouldContain("{{random(10)}}");
    }

    [Fact]
    public async Task Lists_every_consumer_and_stream_when_NATS_returns_them_in_pages()
    {
        var consumers = Enumerable.Range(0, PageSize + 1).Select(number => $"c{number:000}").ToList();
        await _services.CreateStreamAsync("PAGES");
        await Task.WhenAll(consumers.Select(consumer => _services.AddConsumerAsync("PAGES", consumer)));
        await Task.WhenAll(consumers.Select(name => _services.CreateStreamAsync(
            new StreamConfig($"PAGES_{name}", [$"other.{name}"]) { Storage = StreamConfigStorage.Memory })));
        // The last by name, so that it is on the second page.
        await CreateCopyAsync("PAGES_z", From("PAGES"));

        await AssertReceiversAsync("PAGES.a", $"PAGES: {string.Join(", ", consumers)}", "PAGES_z: ");
    }

    [Fact]
    public async Task A_failure_without_its_message_has_no_known_receivers()
    {
        var id = await fixture.AddFailureAsync("GONE", "GONE.a");
        await fixture.Postgres.QueryAsync($"""UPDATE "Failures" SET "Subject" = NULL WHERE "Id" = {id}""");

        var answer = await _browser.SendAsync(HttpMethod.Get, $"/api/failures/{id}/receivers");

        answer.Status.ShouldBe(HttpStatusCode.NotFound);
        answer.Detail.ShouldNotBeNull().ShouldContain("no longer available");
    }

    [Fact]
    public async Task Asking_needs_a_session()
    {
        using var stranger = new Browser(fixture.App);

        (await stranger.SendAsync(HttpMethod.Get, "/api/failures/1/receivers")).Status
            .ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static StreamSource From(string stream, params (string From, string To)[] renames) => new()
    {
        Name = stream,
        SubjectTransforms = renames.Length == 0 ? null : [.. renames.Select(each => Rename(each.From, each.To))]
    };

    private static StreamSource From(string stream, string filter) => new() { Name = stream, FilterSubject = filter };

    private static SubjectTransform Rename(string from, string to) => new() { Src = from, Dest = to };

    private Task CreateCopyAsync(string stream, StreamSource source) =>
        _services.CreateStreamAsync(new StreamConfig { Name = stream, Sources = [source] });

    /// <summary>Waits for the copy, because NATS copies a moment later.</summary>
    private async Task<string> ReadStoredSubjectAsync(string stream)
    {
        await _services.AddConsumerAsync(stream, "probe");
        var probe = await _services.JetStream.GetConsumerAsync(stream, "probe", Cancellation);
        var message = await probe.NextAsync<byte[]>(cancellationToken: Cancellation);
        await _services.JetStream.DeleteConsumerAsync(stream, "probe", Cancellation);
        return message.ShouldNotBeNull($"Nothing was copied to {stream}").Subject;
    }

    private async Task AssertReceiversAsync(string subject, params string[] expected) =>
        (await new FailureList(_browser).ReadReceiversAsync(await fixture.AddFailureAsync("ANY", subject)))
        .Select(receiver => receiver.ToString()).ShouldBe(expected);

    private async Task<Answer> AskAsync(string subject) =>
        await _browser.SendAsync(
            HttpMethod.Get, $"/api/failures/{await fixture.AddFailureAsync("ANY", subject)}/receivers");
}
