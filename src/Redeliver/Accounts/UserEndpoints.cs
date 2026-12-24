using System.Security.Claims;

namespace Redeliver.Accounts;

public static class UserEndpoints
{
    public static void MapUsers(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/users", (UserManagement users, CancellationToken cancellationToken) =>
            users.ListAsync(cancellationToken)).RequireRole(Role.Admin);

        app.MapPost("/api/users", async (
            AddUserRequest request, ClaimsPrincipal admin, UserManagement users, CancellationToken cancellationToken) =>
        {
            await users.AddAsync(
                request.Username.Trim(), request.Role, request.Password, admin.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Admin);

        app.MapPost("/api/users/{id:guid}/role", async (
            Guid id, ChangeRoleRequest request, ClaimsPrincipal admin, UserManagement users, CancellationToken cancellationToken) =>
        {
            await users.ChangeRoleAsync(id, request.Role, admin.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Admin);

        app.MapPost("/api/users/{id:guid}/password", async (
            Guid id, ResetPasswordRequest request, ClaimsPrincipal admin, UserManagement users, CancellationToken cancellationToken) =>
        {
            await users.ResetPasswordAsync(id, request.Password, admin.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Admin);

        app.MapPost("/api/users/{id:guid}/disable", async (
            Guid id, ClaimsPrincipal admin, UserManagement users, CancellationToken cancellationToken) =>
        {
            await users.DisableAsync(id, admin.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Admin);

        app.MapPost("/api/users/{id:guid}/enable", async (
            Guid id, ClaimsPrincipal admin, UserManagement users, CancellationToken cancellationToken) =>
        {
            await users.EnableAsync(id, admin.Identity!.Name!, cancellationToken);
            return TypedResults.NoContent();
        }).RequireRole(Role.Admin);
    }
}
