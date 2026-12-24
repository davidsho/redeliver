using Microsoft.Net.Http.Headers;

namespace Redeliver;

/// <summary>
/// Refuses changes sent by other websites. The session cookie is also SameSite, but browsers count every port of a
/// machine as the same site.
/// </summary>
public static class CrossSiteRequests
{
    public static void RefuseChangesFromOtherSites(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            Validate(context.Request);
            return next(context);
        });

    private static void Validate(HttpRequest request)
    {
        var onlyReads = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        if (!onlyReads && IsFromAnotherSite(request))
        {
            throw new RefusedException(StatusCodes.Status403Forbidden, "This request came from another website.");
        }
    }

    /// <summary>
    /// Browsers send Sec-Fetch-Site over HTTPS and to localhost, and Origin with every change. A request with neither
    /// isn't from a browser, so no website can have sent it.
    /// </summary>
    private static bool IsFromAnotherSite(HttpRequest request)
    {
        var fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        var origin = request.Headers[HeaderNames.Origin].ToString();
        return fetchSite.Length > 0
            ? fetchSite is not ("same-origin" or "none")
            : origin.Length > 0 && !IsThisHost(origin, request.Host);
    }

    /// <summary>Ignores the scheme, because a proxy may receive HTTPS and pass on HTTP.</summary>
    private static bool IsThisHost(string origin, HostString host) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var address)
        && string.Equals(address.Authority, host.Value, StringComparison.OrdinalIgnoreCase);
}
