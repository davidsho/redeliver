using System.Diagnostics;
using System.Net;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>
/// Asks as a monitoring tool does, without signing in. The whole answer is compared, because anyone can read it, so it
/// must hold no address, version or error text.
/// </summary>
public sealed class HealthTests
{
    private const string Live = "/health/live";
    private const string Ready = "/health/ready";

    [Fact]
    public async Task Redeliver_is_ready_when_it_can_use_both_servers()
    {
        var postgres = await PostgresDatabase.CreateAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");

        (await AskAsync(app, Live)).ShouldBe((HttpStatusCode.OK, ""));
        (await AskAsync(app, Ready)).ShouldBe((HttpStatusCode.OK, """{"nats":true,"database":true}"""));
    }

    [Fact]
    public async Task Redeliver_is_live_but_not_ready_without_NATS_or_JetStream()
    {
        const string withoutNats = """{"nats":false,"database":true}""";
        var postgres = await PostgresDatabase.CreateAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");

        await app.Nats.StopAsync();

        (await AskAsync(app, Ready)).ShouldBe((HttpStatusCode.ServiceUnavailable, withoutNats));
        (await AskAsync(app, Live)).Status.ShouldBe(HttpStatusCode.OK);
        await app.Nats.StartAsync(NatsServer.WithoutJetStream);
        (await app.WaitForConnectionStateAsync("jetStreamNotAvailable")).State.ShouldBe("jetStreamNotAvailable");
        (await AskAsync(app, Ready)).ShouldBe((HttpStatusCode.ServiceUnavailable, withoutNats));
    }

    [Fact]
    public async Task Redeliver_is_live_but_not_ready_without_the_database()
    {
        await using var app = await RedeliverApp.StartNewAsync(PostgresServer.Unreachable);
        (await app.WaitForConnectionStateAsync("connected")).State.ShouldBe("connected");

        (await AskAsync(app, Ready))
            .ShouldBe((HttpStatusCode.ServiceUnavailable, """{"nats":true,"database":false}"""));
        (await AskAsync(app, Live)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Redeliver_answers_in_time_when_both_servers_have_frozen(bool beforeItStarts)
    {
        await using var postgres = await PostgresServer.StartNewAsync();
        await using var app = await RedeliverApp.StartNewAsync(postgres.ConnectionString);
        if (!beforeItStarts)
        {
            (await app.WaitForDatabaseStateAsync("connected")).State.ShouldBe("connected");
            (await app.WaitForConnectionStateAsync("connected")).State.ShouldBe("connected");
        }

        await app.Nats.FreezeAsync();
        await postgres.FreezeAsync();

        (await AskAsync(app, Live)).Status.ShouldBe(HttpStatusCode.OK);
        // The second time too, because the first may have left something waiting.
        for (var asked = 0; asked < 2; asked++)
        {
            (await AskAsync(app, Ready))
                .ShouldBe((HttpStatusCode.ServiceUnavailable, """{"nats":false,"database":false}"""));
        }
    }

    /// <summary>Some monitoring tools ask this way, because they need only the status.</summary>
    [Theory]
    [InlineData(Live, HttpStatusCode.OK)]
    [InlineData(Ready, HttpStatusCode.ServiceUnavailable)]
    public async Task Redeliver_answers_a_request_for_only_the_status(string address, HttpStatusCode status)
    {
        await using var app = await RedeliverApp.StartNewAsync(PostgresServer.Unreachable);
        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Head, address);

        using var answer = await client.SendAsync(request, TestContext.Current.CancellationToken);

        answer.StatusCode.ShouldBe(status);
    }

    private static async Task<(HttpStatusCode Status, string Body)> AskAsync(RedeliverApp app, string address)
    {
        // Created first, because that starts the app.
        using var client = app.CreateClient();
        var asked = Stopwatch.StartNew();
        using var answer = await client.GetAsync(address, TestContext.Current.CancellationToken);
        var body = await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        asked.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
        return (answer.StatusCode, body);
    }
}
