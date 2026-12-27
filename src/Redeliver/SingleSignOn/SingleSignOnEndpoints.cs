using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;

using Redeliver.Accounts;

namespace Redeliver.SingleSignOn;

public static class SingleSignOnEndpoints
{
    private const string Home = "/";

    /// <summary>Adds nothing while single sign-on is off. The handler itself answers at the callback address.</summary>
    public static void MapSingleSignOn(this WebApplication app)
    {
        if (app.Services.GetRequiredService<SingleSignOnSettings>().Provider is not null)
        {
            app.MapGet("/api/single-sign-on", StartAsync).AllowAnonymous();
        }
    }

    /// <summary>Sends the browser to the provider. It opens this address itself, so the answer is always a redirect.</summary>
    private static async Task StartAsync(
        string? returnTo, HttpContext context, AdminSetup setup, IdentityProviderCheck check, TimeProvider time)
    {
        var address = IsOnThisSite(returnTo) ? returnTo! : Home;
        try
        {
            if (await setup.IsNeededAsync(context.RequestAborted))
            {
                // The page then asks for the setup code.
                context.Response.Redirect(address);
            }
            else
            {
                await check.ValidateReachableAsync(context.RequestAborted);
                await context.ChallengeAsync(
                    SingleSignOnServices.SchemeName,
                    new AuthenticationProperties { RedirectUri = address, IssuedUtc = time.GetUtcNow() });
            }
        }
        catch (SignInProblemException problem)
        {
            context.Response.RedirectWithProblem(address, problem.Problem);
        }
        catch (RefusedException)
        {
            context.Response.RedirectWithProblem(address, SignInProblem.DatabaseUnavailable);
        }
    }

    /// <summary>
    /// Whether it is an address of Redeliver itself, without the host. A redirect can hold only ASCII, and the page
    /// encodes the rest.
    /// </summary>
    private static bool IsOnThisSite(string? address) =>
        RedirectHttpResult.IsLocalUrl(address) && address!.StartsWith('/') && address.All(char.IsAscii);
}
