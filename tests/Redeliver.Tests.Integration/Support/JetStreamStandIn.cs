using System.Collections.Concurrent;
using System.Text;

using NATS.Client.Core;

using Xunit;

namespace Redeliver.Tests.Integration.Support;

/// <summary>
/// Answers in place of JetStream, for what a single server never does. The server must run without JetStream.
/// </summary>
public sealed class JetStreamStandIn(NatsServer server) : IAsyncDisposable
{
    private readonly NatsConnection _nats = new(NatsOpts.Default with { Url = server.Url });

    private readonly ConcurrentDictionary<string, string[]> _answers = [];

    /// <summary>
    /// Gives requests to $JS.API and this subject these answers in turn, over and over, until this is disposed or the
    /// subject gets other answers.
    /// </summary>
    public async Task AnswerAsync(string subject, params string[] answers)
    {
        var isNew = !_answers.ContainsKey(subject);
        _answers[subject] = answers;
        if (isNew)
        {
            _ = AnswerAllAsync(subject);
            await _nats.PingAsync(TestContext.Current.CancellationToken);
        }
    }

    public ValueTask DisposeAsync() => _nats.DisposeAsync();

    private async Task AnswerAllAsync(string subject)
    {
        var given = 0;
        await foreach (var request in _nats.SubscribeAsync<byte[]>($"$JS.API.{subject}"))
        {
            var answers = _answers[subject];
            await request.ReplyAsync(Encoding.UTF8.GetBytes(answers[given % answers.Length]));
            given++;
        }
    }
}
