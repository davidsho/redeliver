using Microsoft.EntityFrameworkCore;

namespace Redeliver;

/// <summary>
/// The database, for features that read or write it. It checks first, because Redeliver must not change a database
/// that a newer version prepared, and so that a server that doesn't answer is reported within seconds.
/// </summary>
public sealed class UsableDatabase(IDbContextFactory<RedeliverDbContext> contexts, DatabaseCheck check)
{
    public async Task<RedeliverDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        var status = await check.RunAsync(cancellationToken);
        return status.State == DatabaseState.Connected
            ? await contexts.CreateDbContextAsync(cancellationToken)
            : throw RefusedException.BecauseOfTheDatabase();
    }
}
