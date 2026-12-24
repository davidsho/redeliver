namespace Redeliver;

/// <summary>Redeliver won't do what was asked. The message is shown to the user.</summary>
public sealed class RefusedException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    public static RefusedException BecauseOfTheDatabase() =>
        new(StatusCodes.Status503ServiceUnavailable, "Redeliver can't use its database at the moment. Try again shortly.");
}
