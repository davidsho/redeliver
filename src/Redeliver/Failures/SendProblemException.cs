namespace Redeliver.Failures;

/// <summary>JetStream didn't confirm a message that was recorded. The result says what is known about the message.</summary>
public sealed class SendProblemException(AuditResult result, int statusCode, string message)
    : RefusedException(statusCode, message)
{
    public AuditResult Result { get; } = result;
}
