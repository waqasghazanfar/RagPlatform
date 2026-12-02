using LocalRag.Shared;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

/// <summary>Shared PostgreSQL persistence for sync state, admin settings and data-protection keys.</summary>
public sealed class SyncStateDbContext : DbContext, IDataProtectionKeyContext
{
    public SyncStateDbContext(DbContextOptions<SyncStateDbContext> options) : base(options)
    {
    }

    public DbSet<TableSyncState> TableSyncStates => Set<TableSyncState>();

    public DbSet<UrlSyncState> UrlSyncStates => Set<UrlSyncState>();

    public DbSet<UrlRowSyncState> UrlRowSyncStates => Set<UrlRowSyncState>();

    public DbSet<SqlRecordFileState> SqlRecordFileStates => Set<SqlRecordFileState>();

    public DbSet<AdminSetting> AdminSettings => Set<AdminSetting>();

    public DbSet<PendingCommand> PendingCommands => Set<PendingCommand>();

    public DbSet<IngestionWorkItem> IngestionWorkItems => Set<IngestionWorkItem>();

    public DbSet<DocumentIngestionStatus> DocumentIngestionStatuses => Set<DocumentIngestionStatus>();

    public DbSet<UploadedDocument> UploadedDocuments => Set<UploadedDocument>();

    public DbSet<SqlKeylessRecord> SqlKeylessRecords => Set<SqlKeylessRecord>();

    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<ConversationMessage> ConversationMessages => Set<ConversationMessage>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<IngestionWorkerHeartbeat> IngestionWorkerHeartbeats => Set<IngestionWorkerHeartbeat>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UploadedDocument>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.FileName).HasMaxLength(255);
            entity.Property(e => e.ContentKind).HasConversion<string>().HasMaxLength(24);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(24);
            entity.Property(e => e.LastError).HasMaxLength(2048);
            entity.HasIndex(e => new { e.Status, e.UpdatedUtc });
            entity.HasIndex(e => new { e.CreatedUtc, e.Id });
        });

        modelBuilder.Entity<TableSyncState>(entity =>
        {
            entity.HasKey(e => new { e.IndexGeneration, e.TableName });
            entity.Property(e => e.TableName).HasMaxLength(256);
        });

        modelBuilder.Entity<UrlSyncState>(entity =>
        {
            entity.HasKey(e => new { e.IndexGeneration, e.Url });
            entity.Property(e => e.Url).HasMaxLength(2048);
        });

        modelBuilder.Entity<UrlRowSyncState>(entity =>
        {
            entity.HasKey(e => new { e.IndexGeneration, e.MappingScope, e.TableName, e.RowKey });
            entity.Property(e => e.MappingScope).HasMaxLength(256);
            entity.Property(e => e.TableName).HasMaxLength(256);
            entity.Property(e => e.RowKey).HasMaxLength(512);
            entity.Property(e => e.Url).HasMaxLength(2048);
            entity.Property(e => e.ETag).HasMaxLength(512);
            entity.Property(e => e.ContentHash).HasMaxLength(128);
            entity.Property(e => e.ExtractionError).HasMaxLength(2048);
            entity.HasIndex(e => new { e.IndexGeneration, e.MappingScope, e.Url });
            entity.HasIndex(e => new { e.IndexGeneration, e.MappingScope, e.TableName, e.LastCheckedUtc });
        });

        modelBuilder.Entity<SqlRecordFileState>(entity =>
        {
            entity.HasKey(e => new { e.IndexGeneration, e.StateId });
            entity.Property(e => e.StateId).HasMaxLength(64);
            entity.Property(e => e.RecordId).HasMaxLength(64);
            entity.Property(e => e.MappingScope).HasMaxLength(256);
            entity.Property(e => e.TableName).HasMaxLength(256);
            entity.Property(e => e.RowKey).HasMaxLength(1024);
            entity.Property(e => e.PartKey).HasMaxLength(256);
            entity.Property(e => e.Url).HasMaxLength(2048);
            entity.Property(e => e.ETag).HasMaxLength(512);
            entity.Property(e => e.ContentHash).HasMaxLength(128);
            entity.Property(e => e.ContextHash).HasMaxLength(128);
            entity.Property(e => e.ExtractionError).HasMaxLength(2048);
            entity.HasIndex(e => new { e.IndexGeneration, e.RecordId });
            entity.HasIndex(e => new { e.IndexGeneration, e.MappingScope, e.TableName, e.LastCheckedUtc });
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

        modelBuilder.Entity<IngestionWorkItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.MappingId).HasMaxLength(256);
            entity.Property(e => e.SourceKey).HasMaxLength(1024);
            entity.Property(e => e.SourceVersion).HasMaxLength(128);
            entity.Property(e => e.Operation).HasConversion<string>().HasMaxLength(24);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.LastError).HasMaxLength(2048);
            entity.HasIndex(e => new { e.IndexGeneration, e.MappingId, e.SourceKey })
                .IsUnique()
                .HasFilter("\"Status\" = 'Pending'");
            entity.HasIndex(e => new { e.IndexGeneration, e.Status, e.NotBeforeUtc, e.Id });
            entity.HasIndex(e => new { e.IndexGeneration, e.Status, e.UpdatedUtc, e.Id });
            entity.HasIndex(e => new { e.IndexGeneration, e.ClaimedUntilUtc });
        });

        modelBuilder.Entity<DocumentIngestionStatus>(entity =>
        {
            entity.HasKey(e => new { e.IndexGeneration, e.TableName, e.DocumentKey });
            entity.Property(e => e.TableName).HasMaxLength(256);
            entity.Property(e => e.DocumentKey).HasMaxLength(512);
            entity.Property(e => e.SourceVersion).HasMaxLength(128);
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.LastError).HasMaxLength(2048);
            entity.HasIndex(e => new { e.IndexGeneration, e.Status, e.UpdatedUtc });
        });

        modelBuilder.Entity<IngestionWorkerHeartbeat>(entity =>
        {
            entity.HasKey(e => e.WorkerId);
            entity.Property(e => e.WorkerId).HasMaxLength(64);
            entity.Property(e => e.Role).HasMaxLength(24);
            entity.Property(e => e.MachineName).HasMaxLength(128);
            entity.Property(e => e.State).HasConversion<string>().HasMaxLength(24);
            entity.Property(e => e.Activity).HasMaxLength(IngestionWorkerHeartbeat.MaxActivityLength);
            entity.Property(e => e.LastError).HasMaxLength(IngestionWorkerHeartbeat.MaxErrorLength);
        });

        modelBuilder.Entity<SqlKeylessRecord>(entity =>
        {
            entity.HasKey(e => new { e.IndexGeneration, e.TableName, e.RecordKey });
            entity.Property(e => e.TableName).HasMaxLength(256);
            entity.Property(e => e.RecordKey).HasMaxLength(64);
        });

        modelBuilder.Entity<Conversation>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserId).HasMaxLength(256);
            entity.Property(e => e.Title).HasMaxLength(200);
            entity.HasIndex(e => new { e.UserId, e.UpdatedUtc });
            entity.HasIndex(e => e.UpdatedUtc);
        });

        modelBuilder.Entity<ConversationMessage>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Role).HasConversion<string>().HasMaxLength(32);
            entity.Property(e => e.CitationsJson).HasColumnType("jsonb");
            entity.HasIndex(e => new { e.ConversationId, e.CreatedUtc });
            entity.HasOne(e => e.Conversation)
                .WithMany(e => e.Messages)
                .HasForeignKey(e => e.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
