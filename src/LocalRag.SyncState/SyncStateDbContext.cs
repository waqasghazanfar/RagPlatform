using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

/// <summary>
/// SQLite database tracking ingestion sync progress: the last processed change
/// version per SQL table and the last known hash/etag per URL.
/// </summary>
public sealed class SyncStateDbContext : DbContext
{
    public SyncStateDbContext(DbContextOptions<SyncStateDbContext> options) : base(options)
    {
    }

    public DbSet<TableSyncState> TableSyncStates => Set<TableSyncState>();

    public DbSet<UrlSyncState> UrlSyncStates => Set<UrlSyncState>();

    public DbSet<AdminSetting> AdminSettings => Set<AdminSetting>();

    public DbSet<PendingCommand> PendingCommands => Set<PendingCommand>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TableSyncState>(entity =>
        {
            entity.HasKey(e => e.TableName);
            entity.Property(e => e.TableName).HasMaxLength(256);
        });

        modelBuilder.Entity<UrlSyncState>(entity =>
        {
            entity.HasKey(e => e.Url);
            entity.Property(e => e.Url).HasMaxLength(2048);
        });

        modelBuilder.Entity<AdminSetting>(entity =>
        {
            entity.HasKey(e => e.Key);
            entity.Property(e => e.Key).HasMaxLength(256);
        });

        modelBuilder.Entity<PendingCommand>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Payload).HasMaxLength(4096);
        });
    }
}
