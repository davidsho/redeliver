using Redeliver.Accounts;

namespace Redeliver.Copies;

public static class CopyEndpoints
{
    public static void MapCopies(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/copies", (CopyUpkeep upkeep) => upkeep.Statuses).RequireRole(Role.Viewer);
}
