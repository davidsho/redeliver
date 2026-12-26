using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Redeliver;

/// <summary>
/// Lists the account's streams and consumers, and fails if NATS leaves any out. The client can list both, but it drops
/// the names of those NATS couldn't describe.
/// </summary>
public sealed class CompleteLists(NatsJSContext jetStream)
{
    public Task<List<StreamConfig>> ListStreamsAsync(CancellationToken cancellationToken) =>
        ListAsync(async offset =>
        {
            var page = await jetStream.JSRequestResponseAsync<StreamListRequest, StreamListResponse>(
                $"{jetStream.Opts.Prefix}.STREAM.LIST", new StreamListRequest { Offset = offset }, cancellationToken);
            return new Page<StreamConfig>([.. page.Streams.Select(stream => stream.Config)], page.Total, page.Missing);
        });

    public Task<List<ConsumerInfo>> ListConsumersAsync(string stream, CancellationToken cancellationToken) =>
        ListAsync(async offset =>
        {
            var page = await jetStream.JSRequestResponseAsync<ConsumerListRequest, ConsumerListResponse>(
                $"{jetStream.Opts.Prefix}.CONSUMER.LIST.{stream}", new ConsumerListRequest { Offset = offset }, cancellationToken);
            return new Page<ConsumerInfo>(page.Consumers, page.Total, page.Missing);
        });

    private static async Task<List<T>> ListAsync<T>(Func<int, Task<Page<T>>> readPageAsync)
    {
        var all = new List<T>();
        Page<T> page;
        do
        {
            page = await readPageAsync(all.Count);
            ValidateComplete(page.Missing);
            all.AddRange(page.Items);
        }
        while (page.Items.Count > 0 && all.Count < page.Total);

        return all;
    }

    private static void ValidateComplete(ICollection<string>? missing)
    {
        if (missing is { Count: > 0 })
        {
            throw new IncompleteListException(missing);
        }
    }

    private sealed record Page<T>(ICollection<T> Items, int Total, ICollection<string>? Missing);
}

/// <summary>NATS left out streams or consumers, as a cluster does when their servers are down.</summary>
public sealed class IncompleteListException(IEnumerable<string> missing)
    : Exception($"NATS can't describe these at the moment: {string.Join(", ", missing)}.");
