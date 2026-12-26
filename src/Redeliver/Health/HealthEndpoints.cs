namespace Redeliver.Health;

/// <summary>
/// Tells Docker, Kubernetes and monitoring tools whether Redeliver works. They can't sign in, so the answers are for
/// anyone, and hold no address, version or error text.
/// </summary>
public static class HealthEndpoints
{
    public const string Live = "/health/live";

    /// <summary>Some monitoring tools ask only for the status.</summary>
    private static readonly string[] Methods = [HttpMethods.Get, HttpMethods.Head];

    public static void MapHealth(this IEndpointRouteBuilder app)
    {
        // Must not depend on another server, because Kubernetes restarts Redeliver when this fails, which wouldn't
        // bring that server back.
        app.MapMethods(Live, Methods, () => Results.Ok()).AllowAnonymous();
        app.MapMethods("/health/ready", Methods, ReadReadinessAsync).AllowAnonymous();
    }

    private static async Task<IResult> ReadReadinessAsync(
        ConnectionCheck natsCheck, DatabaseCheck databaseCheck, CancellationToken cancellationToken)
    {
        var connections = await Connections.ReadAsync(natsCheck, databaseCheck, cancellationToken);
        var readiness = new Readiness(
            connections.Nats.State == ConnectionState.Connected,
            connections.Database.State == DatabaseState.Connected);

        return Results.Json(
            readiness,
            statusCode: readiness is { Nats: true, Database: true }
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>Whether Redeliver can use each server. NATS counts only with JetStream.</summary>
    private sealed record Readiness(bool Nats, bool Database);
}
