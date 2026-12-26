using System.Diagnostics;
using System.Net;
using System.Text.Json;

using NATS.Client.JetStream.Models;

using Shouldly;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Turns on "keep a copy" as an administrator does, and reads what the page is told about it.</summary>
public abstract class CopyTest : FailureCaptureTest
{
    protected const string Copy = "REDELIVER_COPY_ORDERS";

    protected async Task CreateOrdersAsync(StreamConfigRetention retention, Action<StreamConfig>? change = null)
    {
        var orders = new StreamConfig("ORDERS", ["ORDERS.>"]) { Retention = retention };
        change?.Invoke(orders);
        await Services.CreateStreamAsync(orders);
        await Services.AddConsumerAsync("ORDERS", "billing");
    }

    protected Task StartAppWithCopiesAsync(string streams = "ORDERS", string hours = "", string megabytes = "") =>
        StartAppAsync(copies: new CopyVariables(streams, hours, megabytes));

    protected async Task RestartWithCopiesAsync(string megabytes)
    {
        await StopAppAsync();
        await StartAppWithCopiesAsync(megabytes: megabytes);
        await WaitUntilCopyingAsync();
    }

    protected async Task<IReadOnlyList<ReportedCopy>> ReadCopiesAsync()
    {
        var answer = await Browser!.SendAsync(HttpMethod.Get, "/api/copies");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<IReadOnlyList<ReportedCopy>>(answer.Body, JsonSerializerOptions.Web)!;
    }

    /// <summary>Asks again until the answer is wanted, and fails with the last one if that takes too long.</summary>
    protected async Task<IReadOnlyList<ReportedCopy>> WaitForCopiesAsync(
        Func<IReadOnlyList<ReportedCopy>, bool> isWanted)
    {
        var waited = Stopwatch.StartNew();
        var copies = await ReadCopiesAsync();
        while (!isWanted(copies))
        {
            waited.Elapsed.ShouldBeLessThan(FailureList.TimeToRecover, $"Last answer: {string.Join("; ", copies)}");
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
            copies = await ReadCopiesAsync();
        }

        return copies;
    }

    protected Task WaitUntilCopyingAsync() =>
        WaitForCopiesAsync(copies => copies is [{ Problem: null, Progress: not null }]);

    protected async Task<StreamInfo> ReadInfoAsync(string stream) =>
        (await Services.JetStream.GetStreamAsync(stream, cancellationToken: Cancellation)).Info;

    protected async Task<bool> ExistsAsync(string stream)
    {
        var names = new List<string>();
        await foreach (var name in Services.JetStream.ListStreamNamesAsync(cancellationToken: Cancellation))
        {
            names.Add(name);
        }

        return names.Contains(stream);
    }

    protected async Task WaitUntilExistsAsync(string stream)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        while (!await ExistsAsync(stream))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }

    protected async Task WaitUntilGoneAsync(string stream)
    {
        var waited = Stopwatch.StartNew();
        while (await ExistsAsync(stream))
        {
            waited.Elapsed.ShouldBeLessThan(FailureList.TimeToRecover, $"{stream} is still there");
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
        }
    }

    protected async Task<IReadOnlyList<string>> ListConsumersAsync(string stream = "ORDERS")
    {
        var names = new List<string>();
        await foreach (var name in Services.JetStream.ListConsumerNamesAsync(stream, Cancellation))
        {
            names.Add(name);
        }

        return names;
    }

    protected async Task WaitUntilEmptyAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(FailureList.TimeToRecover);
        while ((await ReadInfoAsync("ORDERS")).State.Messages > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }

    protected async Task PauseCopyingAsync()
    {
        var consumer = (await ListConsumersAsync()).Single(name => name.StartsWith("JS_MIRROR_", StringComparison.Ordinal));
        await Services.JetStream.PauseConsumerAsync("ORDERS", consumer, DateTimeOffset.UtcNow.AddHours(1), Cancellation);
    }
}

public sealed record ReportedCopy(string Stream, string? Problem, ReportedProgress? Progress);

public sealed record ReportedProgress(long Behind, long Held, long Bytes);
