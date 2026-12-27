using System.Security.Claims;
using System.Text.Json;

using Redeliver.Accounts;

namespace Redeliver.SingleSignOn;

/// <summary>
/// What the identity provider says about someone. The issuer and subject together are its own ID for them, which nobody
/// else ever gets. The name is only for people to read: it can change, and someone else can have the same.
/// </summary>
public sealed record ProviderAccount(
    string Issuer, string Subject, string Name, IReadOnlyList<string> RoleValues, bool AreRoleValuesLeftOut)
{
    private const string SubjectClaim = "sub";

    /// <summary>
    /// Holds the names of claims that the provider left out, and where to ask for them. Entra does this to the groups of
    /// someone who is in more than 200.
    /// </summary>
    private const string LeftOutClaim = "_claim_names";

    /// <summary>For someone without a name that can be a username.</summary>
    private const string UnnamedUser = "user";

    /// <summary>What a name must leave of <see cref="Usernames.LongestLength"/> for a number after it.</summary>
    private const int LengthOfNumber = 10;

    private static readonly string[] NameClaims = ["preferred_username", "name"];

    public static ProviderAccount Read(ClaimsPrincipal principal, string roleClaim)
    {
        var subject = principal.FindFirst(SubjectClaim)!;
        return new ProviderAccount(
            subject.Issuer,
            subject.Value,
            NameClaims.Select(claim => principal.FindFirstValue(claim)?.Trim()).FirstOrDefault(CanBeUsername) ?? UnnamedUser,
            [.. principal.FindAll(roleClaim).Select(claim => claim.Value)],
            principal.FindFirstValue(LeftOutClaim) is { } leftOut && Names(leftOut, roleClaim));
    }

    private static bool CanBeUsername(string? name) =>
        Usernames.IsValid(name) && name!.Length <= Usernames.LongestLength - LengthOfNumber;

    private static bool Names(string leftOut, string claim)
    {
        using var names = JsonDocument.Parse(leftOut);
        return names.RootElement.ValueKind == JsonValueKind.Object && names.RootElement.TryGetProperty(claim, out _);
    }
}
