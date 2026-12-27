using System.Net;
using System.Text.Json;

using Shouldly;

namespace Redeliver.Tests.Integration.Support;

/// <summary>Manages users as the page does, for whoever is signed in to the browser.</summary>
public sealed class UserList(Browser browser)
{
    public const string TemporaryPassword = "temporary horse battery";

    public async Task<IReadOnlyList<ReportedUser>> ReadAsync()
    {
        var answer = await browser.SendAsync(HttpMethod.Get, "/api/users");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return JsonSerializer.Deserialize<IReadOnlyList<ReportedUser>>(answer.Body, JsonSerializerOptions.Web)!;
    }

    public async Task<ReportedUser> FindAsync(string username) =>
        (await ReadAsync()).Single(user => user.Username == username);

    public Task<Answer> AddAsync(string username, string role = "viewer", string password = TemporaryPassword) =>
        browser.SendAsync(HttpMethod.Post, "/api/users", new { username, role, password });

    public Task<Answer> ChangeRoleAsync(Guid id, string role) =>
        browser.SendAsync(HttpMethod.Post, $"/api/users/{id}/role", new { role });

    public Task<Answer> ResetPasswordAsync(Guid id, string password = TemporaryPassword) =>
        browser.SendAsync(HttpMethod.Post, $"/api/users/{id}/password", new { password });

    public Task<Answer> DisableAsync(Guid id) => browser.SendAsync(HttpMethod.Post, $"/api/users/{id}/disable");

    public Task<Answer> EnableAsync(Guid id) => browser.SendAsync(HttpMethod.Post, $"/api/users/{id}/enable");
}

public sealed record ReportedUser(Guid Id, string Username, string Role, bool IsDisabled, bool MustChangePassword, bool UsesSingleSignOn);
