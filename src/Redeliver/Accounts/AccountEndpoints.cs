using System.Security.Claims;

using Redeliver.SingleSignOn;

namespace Redeliver.Accounts;

public static class AccountEndpoints
{
    public static void MapAccounts(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup", async (
            AdminSetup setup, SingleSignOnSettings singleSignOn, CancellationToken cancellationToken) =>
        {
            var isNeeded = await setup.IsNeededAsync(cancellationToken);
            return new SetupStatus(isNeeded, OffersSingleSignOn: !isNeeded && singleSignOn.Provider is not null);
        }).AllowAnonymous();

        app.MapPost("/api/setup", (
            SetupRequest request, AdminSetup setup, CallerLimit callers, HttpContext context, CancellationToken cancellationToken) =>
            callers.TakeTurnAsync(
                context.Connection.RemoteIpAddress,
                async attempt =>
                {
                    await setup.CreateFirstAdminAsync(
                        request.Code.Trim(), request.Username.Trim(), request.Password, attempt, cancellationToken);
                    return TypedResults.NoContent();
                },
                cancellationToken)).AllowAnonymous();

        app.MapPost("/api/session", async (
            SignInRequest request, Sessions sessions, CallerLimit callers, HttpContext context, CancellationToken cancellationToken) =>
        {
            var (token, user) = await callers.TakeTurnAsync(
                context.Connection.RemoteIpAddress,
                attempt => sessions.SignInAsync(request.Username.Trim(), request.Password, attempt, cancellationToken),
                cancellationToken);
            SessionAuthentication.SetCookie(context, token);
            return new SignedInUser(user.Username, user.Role, user.MustChangePassword, user.UsesSingleSignOn);
        }).AllowAnonymous();

        app.MapGet("/api/session", (ClaimsPrincipal user) =>
            new SignedInUser(
                user.Identity!.Name!,
                Enum.Parse<Role>(user.FindFirstValue(ClaimTypes.Role)!),
                user.HasClaim(claim => claim.Type == RoleRequirement.MustChangePasswordClaim),
                user.HasClaim(claim => claim.Type == SessionAuthentication.SingleSignOnClaim)))
            .RequireRole(Role.Viewer, evenBeforePasswordChange: true);

        app.MapDelete("/api/session", async (
            ClaimsPrincipal user, Sessions sessions, HttpContext context, CancellationToken cancellationToken) =>
        {
            var token = context.Request.Cookies[SessionAuthentication.CookieName]!;
            await sessions.SignOutAsync(token, user.Identity!.Name!, cancellationToken);
            SessionAuthentication.DeleteCookie(context);
            return TypedResults.NoContent();
        }).RequireRole(Role.Viewer, evenBeforePasswordChange: true);

        app.MapPost("/api/session/password", async (
            ChangePasswordRequest request, ClaimsPrincipal user, Sessions sessions, HttpContext context, CancellationToken cancellationToken) =>
        {
            var token = context.Request.Cookies[SessionAuthentication.CookieName]!;
            await sessions.ChangePasswordAsync(
                token, user.Identity!.Name!, request.CurrentPassword, request.NewPassword, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Viewer, evenBeforePasswordChange: true);
    }
}

public sealed record SetupStatus(bool Needed, bool OffersSingleSignOn);

public sealed record SetupRequest(string Code, string Username, string Password);

public sealed record SignInRequest(string Username, string Password);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record SignedInUser(string Username, Role Role, bool MustChangePassword, bool UsesSingleSignOn);
