using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Authorization;

namespace Redeliver.Accounts;

/// <summary>What a user may do. Each role includes the ones before it, so the order matters.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Role>))]
public enum Role
{
    [JsonStringEnumMemberName("viewer")]
    Viewer,

    [JsonStringEnumMemberName("operator")]
    Operator,

    [JsonStringEnumMemberName("publisher")]
    Publisher,

    [JsonStringEnumMemberName("admin")]
    Admin
}

public static class RoleRequirement
{
    /// <summary>Only users who must change their password have this claim.</summary>
    public const string MustChangePasswordClaim = "redeliver-must-change-password";

    /// <summary>
    /// States the role a request needs. Users without a session get 401, and with a lower role 403. Those who must change
    /// their password first get 403 too, unless the request is one they need for that.
    /// </summary>
    public static TBuilder RequireRole<TBuilder>(
        this TBuilder endpoint, Role role, bool evenBeforePasswordChange = false)
        where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new RequiredRole(role)).RequireAuthorization(PolicyFor(role, evenBeforePasswordChange));

    public static AuthorizationPolicy PolicyFor(Role role, bool evenBeforePasswordChange = false) =>
        new AuthorizationPolicyBuilder()
            .RequireRole(Enum.GetValues<Role>().Where(held => held >= role).Select(held => held.ToString()))
            .RequireAssertion(request =>
                evenBeforePasswordChange || !request.User.HasClaim(claim => claim.Type == MustChangePasswordClaim))
            .Build();
}

/// <summary>Lets a test check that every request states its role.</summary>
public sealed record RequiredRole(Role Role);
