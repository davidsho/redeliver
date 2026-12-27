using Microsoft.EntityFrameworkCore;

using Redeliver.Accounts;
using Redeliver.BulkReplays;
using Redeliver.Failures;

namespace Redeliver;

/// <summary>The app's own data. Each feature adds its tables here, with a migration.</summary>
public sealed class RedeliverDbContext(DbContextOptions<RedeliverDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<Failure> Failures => Set<Failure>();

    public DbSet<BulkReplay> BulkReplays => Set<BulkReplay>();

    public DbSet<BulkReplayItem> BulkReplayItems => Set<BulkReplayItem>();

    /// <summary>
    /// Makes transactions that use the same name take turns, for a check that must still hold when what depends on it
    /// is saved. The turn ends with the transaction.
    /// </summary>
    public Task WaitForTurnAsync(string name, CancellationToken cancellationToken) =>
        Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({name}, 0))", cancellationToken);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.HasIndex(u => u.NormalisedUsername).IsUnique();
            user.HasIndex(u => new { u.Issuer, u.Subject }).IsUnique();
            user.Property(u => u.Role).HasConversion<string>();
        });
        modelBuilder.Entity<Session>().HasKey(session => session.TokenHash);
        modelBuilder.Entity<AuditEntry>(entry =>
        {
            entry.HasIndex(e => new { e.NormalisedUsername, e.At });
            entry.HasIndex(e => new { e.At, e.Id });
            entry.Property(e => e.Action).HasConversion<string>();
            entry.Property(e => e.Result).HasConversion<string>();
        });
        modelBuilder.Entity<Failure>(failure =>
        {
            failure.HasIndex(f => f.AnnouncementId).IsUnique();
            failure.HasIndex(f => new { f.AnnouncedAt, f.Id });
            failure.Property(f => f.Kind).HasConversion<string>();
            failure.Property(f => f.Status).HasConversion<string>().HasDefaultValue(FailureStatus.Open);
        });
        modelBuilder.Entity<BulkReplay>(job =>
        {
            job.Property(j => j.State).HasConversion<string>();
            job.HasMany(j => j.Items).WithOne().HasForeignKey(item => item.BulkReplayId);
        });
        modelBuilder.Entity<BulkReplayItem>(item =>
        {
            item.HasKey(i => new { i.BulkReplayId, i.Position });
            item.Property(i => i.Outcome).HasConversion<string>();
        });
    }
}
