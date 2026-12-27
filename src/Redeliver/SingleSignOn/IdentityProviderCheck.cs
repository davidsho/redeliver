using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Redeliver.SingleSignOn;

/// <summary>
/// Checks that the identity provider answers before a browser is sent there, because the browser's own error wouldn't
/// lead back to Redeliver. It remembers what it has logged, so that many sign-ins during an outage log it once.
/// </summary>
public sealed class IdentityProviderCheck(
    IOptionsMonitor<OpenIdConnectOptions> options, TimeProvider clock, ILogger<IdentityProviderCheck> logger)
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _loggedErrors = [];
    private readonly ServerLog _log = new("the identity provider", clock, logger);

    public async Task ValidateReachableAsync(CancellationToken cancellationToken)
    {
        var handler = options.Get(SingleSignOnServices.SchemeName);
        try
        {
            // Asked each time, because the handler keeps its own copy of the answer for hours.
            using var answer = await handler.Backchannel.GetAsync(handler.MetadataAddress, cancellationToken);
            answer.EnsureSuccessStatusCode();
            await handler.ConfigurationManager!.GetConfigurationAsync(cancellationToken);
        }
        catch (Exception problem) when (IsFromProvider(problem, cancellationToken))
        {
            ReportProblem(problem);
            throw new SignInProblemException(SignInProblem.ProviderUnavailable);
        }
    }

    /// <summary>Only a sign-in that got through shows this, because each of its addresses can have a problem of its own.</summary>
    public void ReportUsable()
    {
        lock (_lock)
        {
            _loggedErrors.Clear();
            _log.ReportUsable();
        }
    }

    public void ReportProblem(Exception problem)
    {
        lock (_lock)
        {
            // Entra adds the time to the message of each error, so the message can't tell whether it has been logged.
            if (FindError(problem) is not { } error || _loggedErrors.Add(error))
            {
                _log.ReportProblem("it can't be reached, or doesn't accept Redeliver's requests", problem, mayBeStarting: false);
            }
        }
    }

    /// <summary>
    /// Whether the provider couldn't be reached. An InvalidOperationException is how the handler says that it couldn't
    /// read the provider's description of itself.
    /// </summary>
    public static bool IsFromProvider(Exception? problem, CancellationToken abandoned) =>
        problem is HttpRequestException or InvalidOperationException
        || (problem is OperationCanceledException && !abandoned.IsCancellationRequested);

    /// <summary>
    /// Whether the provider refused Redeliver itself, such as because its client secret has expired. It doesn't matter then
    /// what the browser sent. The more specific exceptions, an error in the browser's own request and one without a
    /// code can come from whoever sent it.
    /// </summary>
    public static bool IsRefusalOfRedeliver(Exception? problem, IQueryCollection sent) =>
        problem?.GetType() == typeof(OpenIdConnectProtocolException)
        && sent.ContainsKey(OpenIdConnectParameterNames.Code)
        && !sent.ContainsKey(OpenIdConnectParameterNames.Error)
        && FindError(problem) is not ("invalid_grant" or "invalid_request");

    /// <summary>The code that the provider gave for the error, if it gave one. The handler keeps it here.</summary>
    private static string? FindError(Exception problem) => problem.Data["error"] as string;
}
