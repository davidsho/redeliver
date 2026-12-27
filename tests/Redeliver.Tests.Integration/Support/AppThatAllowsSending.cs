namespace Redeliver.Tests.Integration.Support;

/// <summary>An app whose administrator allows edited and new messages to some subjects.</summary>
public sealed class AppThatAllowsSending : AppWithAdmin
{
    /// <summary>The last ones are allowed so that a test sees them refused for another reason.</summary>
    protected override string AllowedSubjects =>
        " edit.*.a , edit.wide.>,edit.é,,own.>, $KV.>, $JS.>, _INBOX.>,unstored.a,ORDERS.> ";
}
