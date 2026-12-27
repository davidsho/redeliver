using System.Net;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

using Redeliver.Accounts;
using Redeliver.Tests.Integration.Support;

using Shouldly;

using Xunit;

namespace Redeliver.Tests.Integration;

/// <summary>Sends every API request as every role.</summary>
public sealed class RoleTests(AppWithAdmin fixture) : IClassFixture<AppWithAdmin>
{
    /// <summary>The role that each request needs, or null if anyone may send it. A new request must be added here.</summary>
    private static readonly Dictionary<string, Role?> Needed = new()
    {
        ["GET /api/connection"] = null,
        ["GET /api/setup"] = null,
        ["POST /api/setup"] = null,
        ["POST /api/session"] = null,
        ["GET /api/session"] = Role.Viewer,
        ["DELETE /api/session"] = Role.Viewer,
        ["POST /api/session/password"] = Role.Viewer,
        ["GET /api/failures"] = Role.Viewer,
        ["GET /api/failures/changes"] = Role.Viewer,
        ["GET /api/failures/counts"] = Role.Viewer,
        ["GET /api/failures/{id:long}"] = Role.Viewer,
        ["GET /api/failures/{id:long}/body"] = Role.Viewer,
        ["GET /api/failures/{id:long}/receivers"] = Role.Viewer,
        ["POST /api/failures/{id:long}/replay"] = Role.Operator,
        ["POST /api/failures/{id:long}/discard"] = Role.Operator,
        ["POST /api/failures/{id:long}/reopen"] = Role.Operator,
        ["GET /api/bulk-replays"] = Role.Viewer,
        ["GET /api/bulk-replays/{id:long}"] = Role.Viewer,
        ["GET /api/bulk-replays/preview"] = Role.Operator,
        ["POST /api/bulk-replays"] = Role.Operator,
        ["POST /api/bulk-replays/{id:long}/cancel"] = Role.Operator,
        ["POST /api/bulk-replays/{id:long}/resume"] = Role.Operator,
        ["GET /api/failures/{id:long}/draft"] = Role.Publisher,
        ["POST /api/failures/{id:long}/edited-copy"] = Role.Publisher,
        ["GET /api/streams/{stream}/messages/{sequence:long}/draft"] = Role.Publisher,
        ["POST /api/streams/{stream}/messages/{sequence:long}/edited-copy"] = Role.Publisher,
        ["GET /api/new-message/draft"] = Role.Publisher,
        ["POST /api/new-message"] = Role.Publisher,
        ["GET /api/receivers"] = Role.Publisher,
        ["GET /api/streams"] = Role.Viewer,
        ["GET /api/streams/{stream}"] = Role.Viewer,
        ["GET /api/streams/{stream}/messages"] = Role.Viewer,
        ["GET /api/streams/{stream}/messages/{sequence:long}"] = Role.Viewer,
        ["GET /api/streams/{stream}/messages/{sequence:long}/body"] = Role.Viewer,
        ["GET /api/copies"] = Role.Viewer,
        ["GET /api/users"] = Role.Admin,
        ["POST /api/users"] = Role.Admin,
        ["POST /api/users/{id:guid}/role"] = Role.Admin,
        ["POST /api/users/{id:guid}/password"] = Role.Admin,
        ["POST /api/users/{id:guid}/disable"] = Role.Admin,
        ["POST /api/users/{id:guid}/enable"] = Role.Admin,
        ["GET /api/audit"] = Role.Admin
    };

    /// <summary>All that someone with a temporary password may do.</summary>
    private static readonly string[] AllowedBeforePasswordChange =
        ["GET /api/session", "DELETE /api/session", "POST /api/session/password"];

    [Fact]
    public void Every_request_states_the_role_it_needs()
    {
        var stated = fixture.App.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.TrimStart('/').StartsWith("api", StringComparison.Ordinal))
            .SelectMany(endpoint => endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods
                .Select(method => ($"{method} {endpoint.RoutePattern.RawText}", Describe(endpoint))));

        stated.ShouldBe(
            Needed.Select(request => (request.Key, request.Value?.ToString() ?? "Anyone")), ignoreOrder: true);

        static string Describe(RouteEndpoint endpoint) =>
            endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
                ? "Anyone"
                : endpoint.Metadata.GetMetadata<RequiredRole>()?.Role.ToString() ?? "Not stated";
    }

    [Theory]
    [InlineData(Role.Viewer)]
    [InlineData(Role.Operator)]
    [InlineData(Role.Publisher)]
    [InlineData(Role.Admin)]
    public async Task Each_role_may_send_what_it_needs_and_gets_403_from_everything_else(Role held)
    {
        await fixture.AddUserAsync($"every-{held}", held.ToString());

        var refused = await FindRefusedAsync($"every-{held}");

        refused.ShouldBe(Needed.Where(request => request.Value > held).Select(request => request.Key), ignoreOrder: true);
    }

    [Fact]
    public async Task With_a_temporary_password_even_an_Admin_gets_403_from_everything_but_changing_it()
    {
        await fixture.AddUserAsync("temporary", "Admin");
        await fixture.Postgres.QueryAsync("""UPDATE "Users" SET "MustChangePassword" = true WHERE "Username" = 'temporary'""");

        var refused = await FindRefusedAsync("temporary");

        refused.ShouldBe(
            Needed.Where(request => request.Value is not null).Select(request => request.Key)
                .Except(AllowedBeforePasswordChange),
            ignoreOrder: true);
    }

    /// <summary>
    /// The requests hold no body and name nothing that exists, so those that are allowed change nothing. Signing out
    /// comes last, because it does work.
    /// </summary>
    private async Task<List<string>> FindRefusedAsync(string username)
    {
        using var browser = new Browser(fixture.App);
        (await browser.SignInAsync(username, AppWithAdmin.Password)).Status.ShouldBe(HttpStatusCode.OK);
        var refused = new List<string>();
        foreach (var request in Needed.Keys.OrderBy(request => request == "DELETE /api/session"))
        {
            var (method, path) = (request.Split(' ')[0], request.Split(' ')[1]);
            var answer = await browser.SendAsync(new HttpMethod(method), Fill(path));
            answer.Status.ShouldNotBe(HttpStatusCode.Unauthorized, request);
            if (answer.Status == HttpStatusCode.Forbidden)
            {
                refused.Add(request);
            }
        }

        return refused;
    }

    private static string Fill(string path) =>
        path.Replace("{id:long}", "0", StringComparison.Ordinal)
            .Replace("{id:guid}", Guid.Empty.ToString(), StringComparison.Ordinal)
            .Replace("{stream}", "NONE", StringComparison.Ordinal)
            .Replace("{sequence:long}", "1", StringComparison.Ordinal);
}
