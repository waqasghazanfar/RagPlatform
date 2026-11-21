using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class SqliteStateImporter(IDbContextFactory<SyncStateDbContext> contextFactory)
    : ISqliteStateImporter
{
    public async Task<SqliteStateImportResult> ImportAsync(
        string sqliteDatabasePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqliteDatabasePath);
        var fullDatabasePath = Path.GetFullPath(sqliteDatabasePath);
        if (!File.Exists(fullDatabasePath))
        {
            throw new FileNotFoundException("The legacy SQLite state database was not found.", fullDatabasePath);
        }

        var keyDirectory = Path.Combine(Path.GetDirectoryName(fullDatabasePath)!, "dp-keys");
        var keyFiles = Directory.Exists(keyDirectory)
            ? Directory.GetFiles(keyDirectory, "key-*.xml").Order(StringComparer.Ordinal).ToArray()
            : [];

        var sqliteConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullDatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        var sourceOptions = new DbContextOptionsBuilder<SyncStateDbContext>()
            .UseSqlite(sqliteConnectionString)
            .Options;

        await using var source = new SyncStateDbContext(sourceOptions);
        var adminSettings = await source.AdminSettings.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var encryptedSqlSettingExists = adminSettings.Any(setting => setting.Key == AdminSettingKeys.SqlConnectionString);
        if (encryptedSqlSettingExists && keyFiles.Length == 0)
        {
            throw new InvalidOperationException(
                $"The legacy database contains an encrypted SQL connection string, but no key-*.xml files were found in '{keyDirectory}'. Import the matching Data Protection key ring before continuing.");
        }

        var tableSyncStates = await source.TableSyncStates.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var urlSyncStates = await source.UrlSyncStates.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var pendingCommands = await source.PendingCommands.AsNoTracking()
            .OrderBy(command => command.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var dataProtectionKeys = new List<DataProtectionKey>(keyFiles.Length);
        foreach (var keyFile in keyFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var xml = await File.ReadAllTextAsync(keyFile, cancellationToken).ConfigureAwait(false);
            _ = XDocument.Parse(xml);
            dataProtectionKeys.Add(new DataProtectionKey
            {
                FriendlyName = Path.GetFileNameWithoutExtension(keyFile),
                Xml = xml,
            });
        }

        await using var target = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await target.AdminSettings.AnyAsync(cancellationToken).ConfigureAwait(false) ||
            await target.TableSyncStates.AnyAsync(cancellationToken).ConfigureAwait(false) ||
            await target.UrlSyncStates.AnyAsync(cancellationToken).ConfigureAwait(false) ||
            await target.PendingCommands.AnyAsync(cancellationToken).ConfigureAwait(false) ||
            await target.IngestionWorkItems.AnyAsync(cancellationToken).ConfigureAwait(false) ||
            await target.DocumentIngestionStatuses.AnyAsync(cancellationToken).ConfigureAwait(false) ||
            await target.Conversations.AnyAsync(cancellationToken).ConfigureAwait(false) ||
            await target.ConversationMessages.AnyAsync(cancellationToken).ConfigureAwait(false) ||
            await target.DataProtectionKeys.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("SQLite state can only be imported into an empty PostgreSQL state database.");
        }

        await using var transaction = await target.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        target.AdminSettings.AddRange(adminSettings);
        target.TableSyncStates.AddRange(tableSyncStates);
        target.UrlSyncStates.AddRange(urlSyncStates);
        target.PendingCommands.AddRange(pendingCommands.Select(command => new PendingCommand
        {
            Type = command.Type,
            Payload = command.Payload,
            CreatedUtc = command.CreatedUtc,
            ProcessedUtc = command.ProcessedUtc,
        }));
        target.DataProtectionKeys.AddRange(dataProtectionKeys);
        await target.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new SqliteStateImportResult(
            adminSettings.Count,
            tableSyncStates.Count,
            urlSyncStates.Count,
            pendingCommands.Count,
            dataProtectionKeys.Count);
    }
}
