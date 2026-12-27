using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace Redeliver.SingleSignOn;

/// <summary>
/// Checks that the identity provider answers before a browser is sent there, because the browser's own error wouldn't
/// lead back to Redeliver. It remembers what it has logged, so that many sign-ins during an outage log it once.
/// </summary>
public sealed class IdentityProviderCheck(
    IOptionsMonitor<OpenIdConnectOptions> options, TimeProvider clock, ILogger<IdentityProviderCheck> logger)
{
    private readonly Lock _lock = new();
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

        lock (_lock)
        {
            _log.ReportUsable();
        }
    }

    public void ReportProblem(Exception problem)
    {
        lock (_lock)
        {
            _log.ReportProblem("it can't be reached, or doesn't answer as one does", problem, mayBeStarting: false);
        }
    }

    /// <summary>
    /// Whether the provider couldn't be reached. An InvalidOperationException is how the handler says that it couldn't
    /// read the provider's description of itself.
    /// </summary>
    public static bool IsFromProvider(Exception? problem, CancellationToken abandoned) =>
        problem is HttpRequestException or InvalidOperationException
        || (problem is OperationCanceledException && !abandoned.IsCancellationRequested);
}
