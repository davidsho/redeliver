using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

using Redeliver.Accounts;

namespace Redeliver.SingleSignOn;

/// <summary>
/// Turns the provider's answer, once ASP.NET Core has checked it, into a session of Redeliver's own. Whatever goes
/// wrong, the browser goes back to the page, which says what.
/// </summary>
public sealed partial class SingleSignOnEvents(
    ProviderSignIn signIn,
    IdentityProvider provider,
    IdentityProviderCheck check,
    CallerLimit callers,
    TimeProvider time,
    ILogger<SingleSignOnEvents> logger)
    : OpenIdConnectEvents
{
    /// <summary>Long enough to find a phone for a second factor.</summary>
    private static readonly TimeSpan TimeToSignIn = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Whether this request got as far as asking the provider about its code. Until then, whoever sent the request chose
    /// any error in it.
    /// </summary>
    private bool _hasAskedProvider;

    /// <summary>ASP.NET Core leaves this to the browser, which deletes its cookies in time if it is an honest one.</summary>
    public override Task AuthorizationCodeReceived(AuthorizationCodeReceivedContext context)
    {
        if (!(context.Properties?.IssuedUtc > time.GetUtcNow() - TimeToSignIn))
        {
            context.Fail("The sign-in took too long.");
        }

        _hasAskedProvider = context.Result is null;

        return Task.CompletedTask;
    }

    public override async Task TicketReceived(TicketReceivedContext context)
    {
        check.ReportUsable();
        var address = context.ReturnUri!;
        try
        {
            var account = ProviderAccount.Read(context.Principal!, provider.RoleClaim);
            var token = await callers.TakeTurnAsync(
                context.HttpContext.Connection.RemoteIpAddress,
                attempt => signIn.SignInAsync(account, attempt, context.HttpContext.RequestAborted),
                context.HttpContext.RequestAborted);
            SessionAuthentication.SetCookie(context.HttpContext, token);
            context.Response.Redirect(address);
        }
        catch (Exception problem) when (FindProblem(problem) is not null)
        {
            if (DatabaseCheck.IsFromPostgres(problem))
            {
                LogDatabaseProblem(problem);
            }

            context.Response.RedirectWithProblem(address, FindProblem(problem)!.Value);
        }

        context.HandleResponse();
    }

    public override async Task RemoteFailure(RemoteFailureContext context)
    {
        var problem = SignInProblem.ProviderUnavailable;
        if (IdentityProviderCheck.IsFromProvider(context.Failure, context.HttpContext.RequestAborted)
            || (_hasAskedProvider && IdentityProviderCheck.IsRefusalOfRedeliver(context.Failure)))
        {
            // Not a failed attempt, because that could stop people from signing in with a password meanwhile.
            check.ReportProblem(context.Failure!);
        }
        else
        {
            problem = await CountRefusalAsync(context);
        }

        // There is no address if the answer doesn't belong to a sign-in that Redeliver started.
        context.Response.RedirectWithProblem(context.Properties?.RedirectUri ?? "/", problem);
        context.HandleResponse();
    }

    /// <summary>Anyone can send an answer that is refused, so an address that sends many is refused before it fills the log.</summary>
    private async Task<SignInProblem> CountRefusalAsync(RemoteFailureContext context)
    {
        SignInProblem problem;
        try
        {
            problem = await callers.TakeTurnAsync(
                context.HttpContext.Connection.RemoteIpAddress,
                attempt =>
                {
                    attempt.CountsAsFailed = true;
                    LogRefused(context.Failure);
                    return Task.FromResult(SignInProblem.AnswerRefused);
                },
                context.HttpContext.RequestAborted);
        }
        catch (RefusedException)
        {
            problem = SignInProblem.TooManyAttempts;
        }

        return problem;
    }

    /// <summary>Returns null for one that Redeliver doesn't expect, which is handled as in any request.</summary>
    private static SignInProblem? FindProblem(Exception exception) =>
        exception switch
        {
            SignInProblemException known => known.Problem,
            RefusedException { StatusCode: StatusCodes.Status429TooManyRequests } => SignInProblem.TooManyAttempts,
            RefusedException { StatusCode: StatusCodes.Status503ServiceUnavailable } => SignInProblem.DatabaseUnavailable,
            _ => DatabaseCheck.IsFromPostgres(exception) ? SignInProblem.DatabaseUnavailable : null
        };

    [LoggerMessage(LogLevel.Warning, "Refused an answer from the identity provider")]
    private partial void LogRefused(Exception? problem);

    [LoggerMessage(LogLevel.Error, "Single sign-on failed because of the database")]
    private partial void LogDatabaseProblem(Exception problem);
}
