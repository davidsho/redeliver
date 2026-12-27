namespace Redeliver.SingleSignOn;

/// <summary>Why single sign-on didn't work. The page has a text for each, by the name in <see cref="SignInProblems"/>.</summary>
public enum SignInProblem
{
    /// <summary>The provider can't be reached, or refuses Redeliver, such as when its client secret has expired.</summary>
    ProviderUnavailable,

    /// <summary>The answer was changed, used before or too old, or the provider said no.</summary>
    AnswerRefused,

    NoRole,

    /// <summary>The provider had more groups for the person than it sends, so it sent none.</summary>
    GroupsLeftOut,

    UserDisabled,

    TooManyAttempts,

    DatabaseUnavailable
}

public sealed class SignInProblemException(SignInProblem problem) : Exception(problem.ToString())
{
    public SignInProblem Problem { get; } = problem;
}

public static class SignInProblems
{
    /// <summary>
    /// Goes back to where the person was, because they can sign in with a password there. The page takes the problem
    /// from the fragment and removes it. It is a name and not a text, so that a link can't make the page say anything.
    /// </summary>
    public static void RedirectWithProblem(this HttpResponse response, string address, SignInProblem problem) =>
        response.Redirect($"{address}#sign-in-problem={problem}");
}
