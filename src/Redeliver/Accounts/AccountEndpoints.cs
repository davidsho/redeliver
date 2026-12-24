using System.Security.Claims;

namespace Redeliver.Accounts;

public static class AccountEndpoints
{
    public static void MapAccounts(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup", async (AdminSetup setup, CancellationToken cancellationToken) =>
            new SetupStatus(await setup.IsNeededAsync(cancellationToken))).AllowAnonymous();

        app.MapPost("/api/setup", async (
            SetupRequest request, AdminSetup setup, CancellationToken cancellationToken) =>
        {
            await setup.CreateFirstAdminAsync(
                request.Code.Trim(), request.Username.Trim(), request.Password, cancellationToken);
            return TypedResults.NoContent();
        }).AllowAnonymous();

        app.MapPost("/api/session", async (
            SignInRequest request, Sessions sessions, HttpContext context, CancellationToken cancellationToken) =>
        {
            var (token, user) = await sessions.SignInAsync(request.Username.Trim(), request.Password, cancellationToken);
            context.Response.Cookies.Append(SessionAuthentication.CookieName, token, CookieOptionsFor(context));
            return new SignedInUser(user.Username, user.Role);
        }).AllowAnonymous();

        app.MapGet("/api/session", (ClaimsPrincipal user) =>
            new SignedInUser(user.Identity!.Name!, Enum.Parse<Role>(user.FindFirstValue(ClaimTypes.Role)!)))
            .RequireRole(Role.Viewer);

        app.MapDelete("/api/session", async (
            ClaimsPrincipal user, Sessions sessions, HttpContext context, CancellationToken cancellationToken) =>
        {
            var token = context.Request.Cookies[SessionAuthentication.CookieName]!;
            await sessions.SignOutAsync(token, user.Identity!.Name!, cancellationToken);
            context.Response.Cookies.Delete(SessionAuthentication.CookieName, CookieOptionsFor(context));
            return TypedResults.NoContent();
        }).RequireRole(Role.Viewer);
    }

    private static CookieOptions CookieOptionsFor(HttpContext context) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        // Always would stop sign-in from working over plain HTTP, which is how Redeliver runs without a proxy.
        Secure = context.Request.IsHttps
    };
}

public sealed record SetupStatus(bool Needed);

public sealed record SetupRequest(string Code, string Username, string Password);

public sealed record SignInRequest(string Username, string Password);

public sealed record SignedInUser(string Username, Role Role);
