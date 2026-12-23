using Microsoft.EntityFrameworkCore;

namespace Redeliver;

/// <summary>The app's own data. Each feature adds its tables here, with a migration.</summary>
public sealed class RedeliverDbContext(DbContextOptions<RedeliverDbContext> options) : DbContext(options);
