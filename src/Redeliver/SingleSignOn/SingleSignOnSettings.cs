using System.Linq.Expressions;

using Redeliver.Accounts;

namespace Redeliver.SingleSignOn;

/// <summary>Whether people can sign in with their work account, from environment variables. The provider is null if not.</summary>
public sealed record SingleSignOnSettings(IdentityProvider? Provider)
{
    private const string AuthoritySetting = "OIDC_AUTHORITY";
    private const string ClientIdSetting = "OIDC_CLIENT_ID";
    private const string ClientSecretSetting = "OIDC_CLIENT_SECRET";
    private const string RoleClaimSetting = "OIDC_ROLE_CLAIM";
    private const string DefaultRoleClaim = "roles";

    private static readonly string[] ProviderSettings = [AuthoritySetting, ClientIdSetting, ClientSecretSetting];

    private static readonly Dictionary<string, Role> RoleSettings = new()
    {
        ["OIDC_VIEWER"] = Role.Viewer,
        ["OIDC_OPERATOR"] = Role.Operator,
        ["OIDC_PUBLISHER"] = Role.Publisher,
        ["OIDC_ADMIN"] = Role.Admin
    };

    /// <summary>
    /// Whose sessions work: while single sign-on is on, only Admins can use a password, so that everyone else is
    /// controlled at the provider. While it is off, nobody who came through the provider gets in.
    /// </summary>
    public Expression<Func<User, bool>> AllowsUser =>
        Provider is null
            ? user => user.Subject == null
            : user => user.Subject != null || user.Role == Role.Admin;

    /// <summary>Whether someone with this role can use a password, so that an Admin can get in if the provider is down.</summary>
    public bool AllowsPassword(Role role) => Provider is null || role == Role.Admin;

    public static SingleSignOnSettings Read(IConfiguration configuration)
    {
        var isOn = ProviderSettings.Any(setting => ReadText(configuration, setting) is not null);
        return new SingleSignOnSettings(isOn ? ReadProvider(configuration) : null);
    }

    private static IdentityProvider ReadProvider(IConfiguration configuration)
    {
        ValidateComplete(configuration);
        var authority = ReadText(configuration, AuthoritySetting)!;
        ValidateAuthority(authority);
        var roles = RoleSettings
            .SelectMany(setting => ReadValues(configuration, setting.Key).Select(value => (Value: value, Role: setting.Value)))
            .ToLookup(granted => granted.Value, granted => granted.Role);
        ValidateGrantsRoles(roles);

        return new IdentityProvider(
            authority,
            ReadText(configuration, ClientIdSetting)!,
            ReadText(configuration, ClientSecretSetting)!,
            ReadText(configuration, RoleClaimSetting) ?? DefaultRoleClaim,
            roles);
    }

    private static string? ReadText(IConfiguration configuration, string setting) =>
        configuration[setting] is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static string[] ReadValues(IConfiguration configuration, string setting) =>
        (configuration[setting] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static void ValidateComplete(IConfiguration configuration)
    {
        var missing = ProviderSettings.Where(setting => ReadText(configuration, setting) is null).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidSettingException(
                $"{string.Join(" and ", missing)} {(missing.Count == 1 ? "is" : "are")} not set. Single sign-on needs "
                + $"{AuthoritySetting}, {ClientIdSetting} and {ClientSecretSetting}. To turn it off, set none of them.");
        }
    }

    /// <summary>Over plain HTTP, anyone on the way could read the client secret and sign in as anybody.</summary>
    private static void ValidateAuthority(string authority)
    {
        if (!Uri.TryCreate(authority, UriKind.Absolute, out var address)
            || !(address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)))
        {
            throw new InvalidSettingException(
                $"{AuthoritySetting} must be the identity provider's address, such as "
                + "https://login.microsoftonline.com/<tenant ID>/v2.0. It must start with https://, unless the provider "
                + "runs on localhost.");
        }
    }

    private static void ValidateGrantsRoles(ILookup<string, Role> roles)
    {
        if (roles.Count == 0)
        {
            throw new InvalidSettingException(
                $"None of {string.Join(", ", RoleSettings.Keys)} is set, so nobody could sign in through the identity "
                + "provider. Set at least one to the groups or roles there that give this role in Redeliver.");
        }
    }
}

/// <summary>
/// The company's identity provider. The roles are what each value of the role claim gives, exactly as it is written there.
/// </summary>
public sealed record IdentityProvider(
    string Authority, string ClientId, string ClientSecret, string RoleClaim, ILookup<string, Role> Roles)
{
    /// <summary>Returns the highest role that any of the values gives, or null if none does.</summary>
    public Role? FindRole(IEnumerable<string> values) =>
        values.SelectMany(value => Roles[value]).Select(role => (Role?)role).Max();
}
