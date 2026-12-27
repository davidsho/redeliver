using System.Net.Mime;

using Microsoft.AspNetCore.Http.HttpResults;

using NATS.Client.JetStream.Models;

using Redeliver.Accounts;

namespace Redeliver.Streams;

public static class StreamEndpoints
{
    public static void MapStreams(this IEndpointRouteBuilder app)
    {
        app.MapGet(
            "/api/streams",
            (AccountStreams streams, CancellationToken cancellationToken) => streams.ListAsync(cancellationToken))
            .RequireRole(Role.Viewer);
        app.MapGet(
            "/api/streams/{stream}",
            (string stream, AccountStreams streams, CancellationToken cancellationToken) =>
                streams.FindAsync(stream, cancellationToken))
            .RequireRole(Role.Viewer);
        app.MapGet(
            "/api/streams/{stream}/messages",
            (string stream, [AsParameters] MessagePlace place, AccountStreams streams, CancellationToken cancellationToken) =>
                streams.ReadPageAsync(stream, place, cancellationToken))
            .RequireRole(Role.Viewer);
        app.MapGet("/api/streams/{stream}/messages/{sequence:long}", OpenAsync).RequireRole(Role.Viewer);
        app.MapGet("/api/streams/{stream}/messages/{sequence:long}/body", DownloadBodyAsync).RequireRole(Role.Viewer);
    }

    private static async Task<OpenedMessage> OpenAsync(
        string stream, long sequence, AccountStreams streams, CancellationToken cancellationToken)
    {
        var message = await streams.ReadMessageAsync(stream, sequence, cancellationToken);
        return new OpenedMessage(
            ListedMessage.Of(message), MessageContent.From(ReadHeaders(message), message.Data.ToArray()));
    }

    /// <summary>Always a file to save, because a browser would run a body that holds HTML or script.</summary>
    private static async Task<FileContentHttpResult> DownloadBodyAsync(
        string stream, long sequence, AccountStreams streams, CancellationToken cancellationToken)
    {
        var message = await streams.ReadMessageAsync(stream, sequence, cancellationToken);
        return TypedResults.File(
            message.Data.ToArray(), MediaTypeNames.Application.Octet, $"{stream}-{sequence}-body");
    }

    internal static byte[]? ReadHeaders(StoredMessage message) =>
        string.IsNullOrEmpty(message.Hdrs) ? null : Convert.FromBase64String(message.Hdrs);
}

public sealed record OpenedMessage(ListedMessage Message, MessageContent Content);
