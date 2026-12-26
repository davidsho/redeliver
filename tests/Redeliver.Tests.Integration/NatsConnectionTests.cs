using System.Diagnostics;

using Microsoft.Extensions.Logging;

using NATS.Jwt;
using NATS.NKeys;

using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

public sealed class NatsConnectionTests
{
    [Fact]
    public async Task The_app_signs_in_to_NATS_with_the_credentials_file()
    {
        var (config, _, credentials) = CreateServerThatNeedsCredentials();
        using var credentialsFile = new TemporaryFile(credentials);
        await using var app = new RedeliverApp(
            await NatsServer.StartNewWithConfigAsync(config), credentialsFile.Path);

        (await app.WaitForConnectionStateAsync("connected")).State.ShouldBe("connected");
    }

    [Fact]
    public async Task The_app_connects_again_after_NATS_refused_its_credentials_for_a_while()
    {
        var (config, refusingConfig, credentials) = CreateServerThatNeedsCredentials();
        using var credentialsFile = new TemporaryFile(credentials);
        await using var app = new RedeliverApp(
            await NatsServer.StartNewWithConfigAsync(config), credentialsFile.Path);
        (await app.WaitForConnectionStateAsync("connected")).State.ShouldBe("connected");

        // By default the NATS client gives up for good at the second refusal in a row.
        await app.Nats.RestartWithConfigAsync(refusingConfig);
        var waited = Stopwatch.StartNew();
        while (await app.Nats.CountRefusalsAsync() < 2 && waited.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        }

        (await app.Nats.CountRefusalsAsync()).ShouldBeGreaterThanOrEqualTo(2, "NATS should have refused the app twice");
        await app.Nats.RestartWithConfigAsync(config);

        (await app.WaitForConnectionStateAsync("connected")).State.ShouldBe("connected");
    }

    [Fact]
    public async Task The_log_says_once_why_the_app_cannot_use_a_malformed_credentials_file()
    {
        using var credentialsFile = new TemporaryFile("not a credentials file");
        await using var app = new RedeliverApp(await NatsServer.StartNewAsync(), credentialsFile.Path);
        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Nats.State.ShouldBe("notConnected");

        app.Clock.Advance(RedeliverApp.TimeForServersToStart);
        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Nats.State.ShouldBe("notConnected");
        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Nats.State.ShouldBe("notConnected");

        app.Log.Where(entry => entry.Category == "Redeliver.ConnectionCheck" && entry.Level >= LogLevel.Warning)
            .ShouldHaveSingleItem().Exception.ShouldNotBeNull();
    }

    [Fact]
    public async Task Without_the_credentials_NATS_asks_for_the_app_is_not_connected()
    {
        var (config, _, _) = CreateServerThatNeedsCredentials();
        await using var app = new RedeliverApp(await NatsServer.StartNewWithConfigAsync(config));

        (await app.ReadConnectionsAsync(TestContext.Current.CancellationToken)).Nats.State.ShouldBe("notConnected");
        (await app.Nats.CountRefusalsAsync()).ShouldBeGreaterThan(0, "NATS should have been reached, and refused the app");
        app.Clock.Advance(RedeliverApp.TimeForServersToStart);
        await app.WaitForLogAsync("Redeliver.ConnectionCheck", entry =>
            entry.Exception?.ToString().Contains("Authorization Violation", StringComparison.OrdinalIgnoreCase) == true);
        app.Log.ShouldNotContain(entry =>
            entry.Level >= LogLevel.Warning && entry.Category!.StartsWith("NATS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_NATS_stops_answering_the_app_says_so_in_time_for_the_page_to_show_it()
    {
        await using var app = await RedeliverApp.StartNewAsync();
        (await app.WaitForConnectionStateAsync("connected")).State.ShouldBe("connected");
        await app.Nats.FreezeAsync();

        var asked = Stopwatch.StartNew();
        var connections = await app.ReadConnectionsAsync(TestContext.Current.CancellationToken);

        connections.Nats.State.ShouldBe("notConnected");
        asked.Elapsed.ShouldBeLessThan(RedeliverApp.TimeToAnswer);
        app.Log.ShouldContain(entry =>
            entry.Category == "Redeliver.ConnectionCheck" && entry.Exception is TimeoutException);
    }

    /// <summary>The refusing config is the same server before it knows the account the credentials belong to.</summary>
    private static (string Config, string RefusingConfig, string Credentials) CreateServerThatNeedsCredentials()
    {
        var operatorKey = KeyPair.CreatePair(PrefixByte.Operator);
        var systemKey = KeyPair.CreatePair(PrefixByte.Account);
        var accountKey = KeyPair.CreatePair(PrefixByte.Account);
        var userKey = KeyPair.CreatePair(PrefixByte.User);

        var operatorClaims = NatsJwt.NewOperatorClaims(operatorKey.GetPublicKey());
        operatorClaims.Operator.SystemAccount = systemKey.GetPublicKey();
        var systemClaims = NatsJwt.NewAccountClaims(systemKey.GetPublicKey());
        var accountClaims = NatsJwt.NewAccountClaims(accountKey.GetPublicKey());
        accountClaims.Account.Limits.DiskStorage = -1;
        accountClaims.Account.Limits.MemoryStorage = -1;
        var userClaims = NatsJwt.NewUserClaims(userKey.GetPublicKey());

        string ConfigWith(string account) =>
            $$"""
              operator: {{NatsJwt.EncodeOperatorClaims(operatorClaims, operatorKey)}}
              resolver: MEMORY
              resolver_preload: {
                {{systemKey.GetPublicKey()}}: {{NatsJwt.EncodeAccountClaims(systemClaims, operatorKey)}}
                {{account}}
              }
              jetstream: enabled
              """;
        var account = $"{accountKey.GetPublicKey()}: {NatsJwt.EncodeAccountClaims(accountClaims, operatorKey)}";
        var credentials =
            $"""
             -----BEGIN NATS USER JWT-----
             {NatsJwt.EncodeUserClaims(userClaims, accountKey)}
             ------END NATS USER JWT------

             -----BEGIN USER NKEY SEED-----
             {userKey.GetSeed()}
             ------END USER NKEY SEED------
             """;
        return (ConfigWith(account), ConfigWith(account: ""), credentials);
    }
}
