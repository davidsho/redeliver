using System.Security.Claims;

using Redeliver.Accounts;
using Redeliver.Receivers;

namespace Redeliver.Editing;

public static class EditEndpoints
{
    public static void MapEditing(this IEndpointRouteBuilder app)
    {
        app.MapGet(
            "/api/failures/{id:long}/draft",
            (long id, EditedCopies copies, CancellationToken cancellationToken) =>
                copies.StartFromFailureAsync(id, cancellationToken))
            .RequireRole(Role.Publisher);
        app.MapPost(
            "/api/failures/{id:long}/edited-copy",
            (long id, FailureCopyRequest request, ClaimsPrincipal user, EditedCopies copies, CancellationToken cancellationToken) =>
                copies.SendFromFailureAsync(id, request, user.Identity!.Name!, cancellationToken))
            .RequireRole(Role.Publisher);
        app.MapGet(
            "/api/streams/{stream}/messages/{sequence:long}/draft",
            (string stream, long sequence, EditedCopies copies, CancellationToken cancellationToken) =>
                copies.StartFromStreamAsync(stream, sequence, cancellationToken))
            .RequireRole(Role.Publisher);
        app.MapPost(
            "/api/streams/{stream}/messages/{sequence:long}/edited-copy",
            (string stream, long sequence, StoredCopyRequest request, ClaimsPrincipal user, EditedCopies copies,
                CancellationToken cancellationToken) =>
                copies.SendFromStreamAsync(stream, sequence, request, user.Identity!.Name!, cancellationToken))
            .RequireRole(Role.Publisher);
        app.MapGet("/api/receivers", FindReceiversAsync).RequireRole(Role.Publisher);
    }

    /// <summary>Returns who would receive a message sent to the subject, or why it can't be sent there.</summary>
    private static async Task<IReadOnlyList<Receiver>> FindReceiversAsync(
        string subject, AllowedSubjects allowed, ReceiverFinder receivers, CancellationToken cancellationToken)
    {
        AllowedSubjects.ValidateSubject(subject);
        allowed.ValidateAllowed(subject);
        return await receivers.FindAsync(subject, cancellationToken);
    }
}
