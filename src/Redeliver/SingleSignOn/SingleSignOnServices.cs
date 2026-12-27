using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Redeliver.SingleSignOn;

public static class SingleSignOnServices
{
    public const string SchemeName = "SingleSignOn";

    /// <summary>An administrator registers this address with the provider, so changing it is a breaking change.</summary>
    public const string CallbackPath = "/api/single-sign-on/callback";

    /// <summary>
    /// Adds ASP.NET Core's OpenID Connect handler. It only checks who someone is, and never decides who sent a request:
    /// that stays with the session.
    /// </summary>
    public static void AddSingleSignOn(this IServiceCollection services, IdentityProvider provider)
    {
        services.AddSingleton(provider);
        services.AddSingleton<IdentityProviderCheck>();
        services.AddScoped<ProviderSignIn>();
        services.AddScoped<SingleSignOnEvents>();
        // Encrypts what the browser keeps while someone signs in. After a restart they have to start again, but there
        // are no keys to store.
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        // Redeliver logs the problems itself. The handler would log them again, and at lower levels also what the
        // provider sent.
        services.AddLogging(logging => logging.AddFilter("Microsoft.AspNetCore.Authentication.OpenIdConnect", LogLevel.None));
        // What AddOpenIdConnect does, but that needs AddAuthentication, which would store keys. Program.cs says more.
        services.AddSingleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>();
        new AuthenticationBuilder(services).AddRemoteScheme<OpenIdConnectOptions, OpenIdConnectHandler>(
            SchemeName, displayName: null, options => Configure(options, provider));
    }

    private static void Configure(OpenIdConnectOptions options, IdentityProvider provider)
    {
        options.Authority = provider.Authority;
        options.ClientId = provider.ClientId;
        options.ClientSecret = provider.ClientSecret;
        options.RequireHttpsMetadata = new Uri(provider.Authority).Scheme == Uri.UriSchemeHttps;
        options.CallbackPath = CallbackPath;
        // Signing out of the provider isn't offered, so nothing may answer at these addresses.
        options.RemoteSignOutPath = default;
        options.SignedOutCallbackPath = default;
        options.ResponseType = OpenIdConnectResponseType.Code;
        // An answer sent as a form would be refused as a change from another website, and arrive without cookies.
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.UsePkce = true;
        options.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;
        // Otherwise it renames some claims, such as "roles".
        options.MapInboundClaims = false;
        options.SaveTokens = false;
        options.BackchannelTimeout = TimeSpan.FromSeconds(10);
        options.EventsType = typeof(SingleSignOnEvents);
        foreach (var cookie in new[] { options.CorrelationCookie, options.NonceCookie })
        {
            // Not Strict, because the browser must send them when it comes back from the provider.
            cookie.SameSite = SameSiteMode.Lax;
            // Always would stop it from working over plain HTTP, as for the session cookie.
            cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        }
    }
}
