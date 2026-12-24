using Microsoft.AspNetCore.Diagnostics;

namespace Redeliver;

/// <summary>Tells the page why a request was refused, including when the database fails part way through it.</summary>
public sealed partial class RefusalHandler(ILogger<RefusalHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var refusal = exception as RefusedException;
        if (DatabaseCheck.IsFromPostgres(exception))
        {
            LogDatabaseProblem(exception);
            refusal = RefusedException.BecauseOfTheDatabase();
        }

        if (refusal is not null)
        {
            await TypedResults.Problem(refusal.Message, statusCode: refusal.StatusCode).ExecuteAsync(httpContext);
        }

        return refusal is not null;
    }

    [LoggerMessage(LogLevel.Error, "A request failed because of the database")]
    private partial void LogDatabaseProblem(Exception problem);
}
