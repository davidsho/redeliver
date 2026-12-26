namespace Redeliver.Health;

/// <summary>
/// Tells Docker, Kubernetes and monitoring tools whether Redeliver works. They can't sign in, so the answers are for
/// anyone, and hold no address, version or error text.
/// </summary>
public static class HealthEndpoints
{
    public const string Live = "/health/live";

    public static void MapHealth(this IEndpointRouteBuilder app)
    {
        // Must not depend on another server, because Kubernetes restarts Redeliver when this fails, which wouldn't
        // bring that server back.
        app.MapGet(Live, () => Results.Ok()).AllowAnonymous();
        app.MapGet("/health/ready", ReadReadinessAsync).AllowAnonymous();
    }

    private static async Task<IResult> ReadReadinessAsync(
        ConnectionCheck natsCheck, DatabaseCheck databaseCheck, CancellationToken cancellationToken)
    {
        // At the same time, so that the answer takes no longer than the slower one.
        var nats = natsCheck.RunAsync(cancellationToken);
        var database = databaseCheck.RunAsync(cancellationToken);
        await Task.WhenAll(nats, database);
        var readiness = new Readiness(
            (await nats).State == ConnectionState.Connected, (await database).State == DatabaseState.Connected);

        return Results.Json(
            readiness,
            statusCode: readiness is { Nats: true, Database: true }
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>Whether Redeliver can use each server. NATS counts only with JetStream.</summary>
    private sealed record Readiness(bool Nats, bool Database);
}
