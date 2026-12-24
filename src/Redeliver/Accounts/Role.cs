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
    /// <summary>States the role a request needs. Users with a lower one get 403, and without a session 401.</summary>
    public static TBuilder RequireRole<TBuilder>(this TBuilder endpoint, Role role)
        where TBuilder : IEndpointConventionBuilder =>
        endpoint.RequireAuthorization(PolicyFor(role));

    public static AuthorizationPolicy PolicyFor(Role role) =>
        new AuthorizationPolicyBuilder()
            .RequireRole(Enum.GetValues<Role>().Where(held => held >= role).Select(held => held.ToString()))
            .Build();
}
