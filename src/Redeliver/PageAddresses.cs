using System.Net.Mime;

namespace Redeliver;

/// <summary>
/// Answers the addresses of the page itself, which reads from the address what to show. They are for anyone, because
/// the page holds the sign-in form.
/// </summary>
public static class PageAddresses
{
    private const string Page = "index.html";

    public static void MapPage(this IEndpointRouteBuilder app)
    {
        app.MapFallbackToFile("/failures", Page).AllowAnonymous();
        app.MapFallbackToFile("/failures/{id:long}", Page).AllowAnonymous();
        app.MapFallbackToFile("/messages", Page).AllowAnonymous();
        app.MapFallbackToFile("/messages/{sequence:long}", Page).AllowAnonymous();
        app.MapFallbackToFile("/new-message", Page).AllowAnonymous();
        app.MapFallbackToFile("/bulk-replays", Page).AllowAnonymous();
        app.MapFallbackToFile("/bulk-replays/new", Page).AllowAnonymous();
        app.MapFallbackToFile("/bulk-replays/{id:long}", Page).AllowAnonymous();
        app.MapFallbackToFile("/users", Page).AllowAnonymous();
        app.MapFallbackToFile("/audit", Page).AllowAnonymous();
        app.MapFallbackToFile("/password", Page).AllowAnonymous();
        app.MapGet("/{*address:regex(^(?!api(/|$)))}", AnswerUnknownAsync).WithOrder(int.MaxValue).AllowAnonymous();
    }

    /// <summary>The page says that the address doesn't exist, and the status tells everything that isn't a person.</summary>
    private static async Task AnswerUnknownAsync(HttpResponse response, IWebHostEnvironment environment)
    {
        response.StatusCode = StatusCodes.Status404NotFound;
        response.ContentType = MediaTypeNames.Text.Html;
        await response.SendFileAsync(environment.WebRootFileProvider.GetFileInfo(Page));
    }
}
