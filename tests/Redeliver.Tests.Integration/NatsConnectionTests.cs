using System.Diagnostics;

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
        var (config, credentials) = CreateServerThatNeedsCredentials();
        var credentialsFile = Path.GetTempFileName();
        await File.WriteAllTextAsync(credentialsFile, credentials, TestContext.Current.CancellationToken);
        try
        {
            await using var app = new RedeliverApp(await NatsServer.StartNewWithConfigAsync(config), credentialsFile);

            (await app.WaitForConnectionStateAsync("connected")).State.ShouldBe("connected");
        }
        finally
        {
            File.Delete(credentialsFile);
        }
    }

    [Fact]
    public async Task Without_the_credentials_NATS_asks_for_the_app_is_not_connected()
    {
        var (config, _) = CreateServerThatNeedsCredentials();
        await using var app = new RedeliverApp(await NatsServer.StartNewWithConfigAsync(config));

        (await app.ReadConnectionAsync()).State.ShouldBe("notConnected");
    }

    [Fact]
    public async Task When_NATS_stops_answering_the_app_says_so_in_time_for_the_page_to_show_it()
    {
        await using var app = await RedeliverApp.StartNewAsync();
        (await app.ReadConnectionAsync()).State.ShouldBe("connected");
        await app.Nats.FreezeAsync();

        var asked = Stopwatch.StartNew();
        var connection = await app.ReadConnectionAsync();

        connection.State.ShouldBe("notConnected");
        // The page asks every 3 seconds and must show the change within 10.
        asked.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    private static (string Config, string Credentials) CreateServerThatNeedsCredentials()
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

        var config =
            $$"""
              operator: {{NatsJwt.EncodeOperatorClaims(operatorClaims, operatorKey)}}
              resolver: MEMORY
              resolver_preload: {
                {{systemKey.GetPublicKey()}}: {{NatsJwt.EncodeAccountClaims(systemClaims, operatorKey)}}
                {{accountKey.GetPublicKey()}}: {{NatsJwt.EncodeAccountClaims(accountClaims, operatorKey)}}
              }
              jetstream: enabled
              """;
        var credentials =
            $"""
             -----BEGIN NATS USER JWT-----
             {NatsJwt.EncodeUserClaims(userClaims, accountKey)}
             ------END NATS USER JWT------

             -----BEGIN USER NKEY SEED-----
             {userKey.GetSeed()}
             ------END USER NKEY SEED------
             """;
        return (config, credentials);
    }
}
