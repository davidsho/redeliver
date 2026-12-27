namespace Redeliver.Accounts;

internal static class Usernames
{
    public const int LongestLength = 100;

    /// <summary>"David" and "david" are the same user.</summary>
    public static string Normalise(string username) => username.Normalize().ToUpperInvariant();

    public static bool IsValid(string? username) =>
        !string.IsNullOrWhiteSpace(username) && username.Length <= LongestLength && !username.Any(char.IsControl);

    public static void Validate(string username)
    {
        if (!IsValid(username))
        {
            throw new RefusedException(
                StatusCodes.Status400BadRequest, $"Enter a username of up to {LongestLength} characters.");
        }
    }
}
