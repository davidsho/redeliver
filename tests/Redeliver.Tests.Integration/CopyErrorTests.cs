using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>What Redeliver does with its copies when NATS can't tell it enough about them.</summary>
public sealed class CopyErrorTests
{
    private const string Copy = "REDELIVER_COPY_ORDERS";
    private const string UpkeepCategory = "Redeliver.Copies.CopyUpkeep";

    /// <summary>
    /// A cluster does this when a consumer's servers are down. Taking it for "no consumer" would delete the copy
    /// without waiting, or show a copy that is running as not copying yet.
    /// </summary>
    [Theory]
    [InlineData("ORDERS")]
    [InlineData("")]
    public async Task A_consumer_that_NATS_cannot_describe_is_named_and_the_copy_is_not_deleted(string configured)
    {
        var nats = await NatsServer.StartNewAsync();
        await nats.RestartAsync(NatsServer.WithoutJetStream);
        await using var standIn = new JetStreamStandIn(nats);
        // The client asks for pages until one is empty.
        await standIn.AnswerAsync(
            "STREAM.NAMES", $$"""{"total":1,"streams":["{{Copy}}"]}""", """{"total":1,"streams":[]}""");
        await standIn.AnswerAsync(
            "STREAM.INFO.ORDERS",
            """
            {"created":"2026-01-01T00:00:00Z","state":{"messages":3,"last_seq":3},
             "config":{"name":"ORDERS","subjects":["ORDERS.>"],"retention":"workqueue"}}
            """);
        await standIn.AnswerAsync(
            $"STREAM.INFO.{Copy}",
            $$$"""
            {"created":"2026-01-01T00:00:00Z","state":{"messages":3,"last_seq":3},
             "config":{"name":"{{{Copy}}}","mirror":{"name":"ORDERS"},"metadata":{"redeliver.copy":"true"},
                       "max_age":86400000000000,"max_bytes":1073741824}}
            """);
        await standIn.AnswerAsync(
            "STREAM.INFO.REDELIVER_FAILURES",
            """{"error":{"code":404,"err_code":10059,"description":"stream not found"}}""");
        await standIn.AnswerAsync("CONSUMER.LIST.ORDERS", """{"total":1,"consumers":[],"missing":["LOST"]}""");
        await standIn.AnswerAsync(
            $"STREAM.DELETE.{Copy}", """{"error":{"code":500,"err_code":1,"description":"should not be deleted"}}""");

        await using var app = new RedeliverApp(nats, copies: new CopyVariables(configured));
        using var client = app.CreateClient();

        await app.WaitForLogAsync(UpkeepCategory, entry => entry.Message.Contains("LOST", StringComparison.Ordinal));
        app.Log.ShouldNotContain(entry => entry.Message.Contains("should not be deleted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_log_says_once_why_copies_that_are_not_wanted_any_more_cannot_be_found()
    {
        var nats = await NatsServer.StartNewAsync();
        await nats.RestartAsync(NatsServer.WithoutJetStream);

        await using var app = new RedeliverApp(nats);
        using var client = app.CreateClient();

        await app.WaitForLogAsync(
            UpkeepCategory, entry => entry.Message.Contains("COPY_STREAMS", StringComparison.Ordinal));
        // Long enough for two more checks.
        await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        app.Log.Count(entry => entry.Category == UpkeepCategory).ShouldBe(1);
    }
}
