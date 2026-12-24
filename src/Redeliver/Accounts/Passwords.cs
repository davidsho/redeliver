using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Redeliver.Accounts;

/// <summary>Hashes passwords with ASP.NET Core's hasher, so that they can be checked but not read back.</summary>
internal static class Passwords
{
    private const int ShortestLength = 12;

    /// <summary>Far longer than anyone needs. It limits the work one request can ask for.</summary>
    private const int LongestLength = 1000;

    /// <summary>What OWASP recommends for PBKDF2 with SHA-512, which is what the hasher uses.</summary>
    private const int Iterations = 210_000;

    private static readonly PasswordHasher<object> Hasher =
        new(Options.Create(new PasswordHasherOptions { IterationCount = Iterations }));

    /// <summary>
    /// Leaves processors free for everyone else when many people, or one attacker, sign in at once. The rest wait.
    /// </summary>
    private static readonly SemaphoreSlim Turns = new(Math.Max(1, Environment.ProcessorCount / 2));

    private static readonly object NoUser = new();
    private static readonly string HashOfNoPassword = Hash(Guid.NewGuid().ToString());

    public static string Hash(string password) => Hasher.HashPassword(NoUser, password);

    /// <summary>Waits until <see cref="Matches"/> may be called. Dispose what it returns to let the next one in.</summary>
    public static async Task<IDisposable> WaitForTurnAsync(CancellationToken cancellationToken)
    {
        await Turns.WaitAsync(cancellationToken);
        return new Turn();
    }

    /// <summary>
    /// Takes as long when there is no such user, and so no hash, so that the time doesn't reveal which usernames exist.
    /// Call it only during a turn from <see cref="WaitForTurnAsync"/>, or nothing limits how many processors it takes.
    /// </summary>
    public static bool Matches(string? hash, string password)
    {
        var result = Hasher.VerifyHashedPassword(NoUser, hash ?? HashOfNoPassword, password);
        return hash is not null && result != PasswordVerificationResult.Failed;
    }

    public static void ValidateNew(string password)
    {
        if (CountCharacters(password) < ShortestLength)
        {
            throw new RefusedException(
                StatusCodes.Status400BadRequest, $"Use a password of at least {ShortestLength} characters.");
        }

        ValidateLength(password);
    }

    public static void ValidateLength(string password)
    {
        if (CountCharacters(password) > LongestLength)
        {
            throw new RefusedException(
                StatusCodes.Status400BadRequest, $"Use a password of up to {LongestLength} characters.");
        }
    }

    /// <summary>An emoji is one character to the person typing it, but two in a string's length.</summary>
    private static int CountCharacters(string password) => password.EnumerateRunes().Count();

    private sealed class Turn : IDisposable
    {
        public void Dispose() => Turns.Release();
    }
}
