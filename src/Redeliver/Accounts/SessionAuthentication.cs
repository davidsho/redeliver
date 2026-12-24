using System.Security.Claims;
using System.Text.Encodings.Web;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Redeliver.Accounts;

/// <summary>
/// Finds who sent a request from the session cookie. ASP.NET Core's own cookie sign-in keeps the user in the cookie,
/// so signing out wouldn't stop a copy of it from working.
/// </summary>
public sealed class SessionAuthentication(
    Sessions sessions, IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Session";
    public const string CookieName = "redeliver-session";

    /// <summary>
    /// The page sends this when it refreshes by itself. That must not count as using the session, or one left open on
    /// an unattended screen would never end.
    /// </summary>
    public const string AutomaticHeader = "Redeliver-Automatic";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = Request.Cookies[CookieName];
        // Requests that anyone may send must work without the database, so that the page can say it isn't available.
        var isForAnyone = Context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null;
        var isAutomatic = Request.Headers.ContainsKey(AutomaticHeader);
        var user = isForAnyone || string.IsNullOrEmpty(token)
            ? null
            : await sessions.UseAsync(token, isAutomatic, Context.RequestAborted);
        return user is null
            ? AuthenticateResult.NoResult()
            : AuthenticateResult.Success(new AuthenticationTicket(PrincipalFor(user), SchemeName));
    }

    private static ClaimsPrincipal PrincipalFor(User user) =>
        new(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
                .. MustChangePasswordClaims(user)
            ],
            SchemeName));

    private static IEnumerable<Claim> MustChangePasswordClaims(User user) =>
        user.MustChangePassword ? [new Claim(RoleRequirement.MustChangePasswordClaim, "true")] : [];
}
