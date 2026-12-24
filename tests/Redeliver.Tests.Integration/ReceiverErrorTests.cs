using System.Diagnostics;
using System.Net;
using System.Text;

using NATS.Client.Core;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// An incomplete answer from NATS must never look like a complete list of receivers. Each test has servers of its own,
/// because a frozen NATS can't be restarted.
/// </summary>
public sealed class ReceiverErrorTests : IAsyncLifetime
{
    /// <summary>How long the page waits for this answer.</summary>
    private static readonly TimeSpan TimeThePageWaits = TimeSpan.FromSeconds(10);

    private readonly AppWithAdmin _servers = new();

    private Browser _browser = null!;

    public async ValueTask InitializeAsync()
    {
        await _servers.InitializeAsync();
        _browser = new Browser(_servers.App);
        (await _browser.SignInAsync(AppWithAdmin.Admin, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
    }

    public async ValueTask DisposeAsync()
    {
        _browser.Dispose();
        await _servers.DisposeAsync();
    }

    [Fact]
    public async Task NATS_not_answering_is_an_error_in_time_for_the_page_to_show_it()
    {
        await _servers.App.Nats.FreezeAsync();
        var asked = Stopwatch.StartNew();

        await AssertIsAnErrorAsync();

        asked.Elapsed.ShouldBeLessThan(TimeThePageWaits);
    }

    [Fact]
    public async Task JetStream_not_being_available_is_an_error()
    {
        await _servers.App.Nats.RestartAsync(NatsServer.WithoutJetStream);

        await AssertIsAnErrorAsync();
    }

    /// <summary>
    /// A cluster names the streams and consumers whose servers are down. The test answers in place of JetStream,
    /// because a single server never does this.
    /// </summary>
    [Theory]
    [InlineData("""{"total":1,"streams":[],"missing":["LOST"]}""", """{"total":0,"consumers":[]}""")]
    [InlineData(
        """{"total":1,"streams":[{"config":{"name":"KNOWN","subjects":["known.>"]}}]}""",
        """{"total":1,"consumers":[],"missing":["LOST"]}""")]
    public async Task Streams_or_consumers_that_NATS_cannot_describe_are_named_in_an_error(string streams, string consumers)
    {
        await _servers.App.Nats.RestartAsync(NatsServer.WithoutJetStream);
        await using var standIn = new NatsConnection(NatsOpts.Default with { Url = _servers.App.Nats.Url });
        // They end when the connection is disposed.
        _ = AnswerAsync(standIn, "$JS.API.STREAM.LIST", streams);
        _ = AnswerAsync(standIn, "$JS.API.CONSUMER.LIST.KNOWN", consumers);
        await standIn.PingAsync(TestContext.Current.CancellationToken);

        (await AssertIsAnErrorAsync()).ShouldContain("LOST");
    }

    private static async Task AnswerAsync(NatsConnection nats, string subject, string answer)
    {
        await foreach (var request in nats.SubscribeAsync<byte[]>(subject))
        {
            await request.ReplyAsync(Encoding.UTF8.GetBytes(answer));
        }
    }

    private async Task<string> AssertIsAnErrorAsync()
    {
        var id = await _servers.AddFailureAsync("KNOWN", "known.a");
        var answer = await _browser.SendAsync(HttpMethod.Get, $"/api/failures/{id}/receivers");
        answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable, answer.Body);
        return answer.Detail.ShouldNotBeNull();
    }
}
