using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

/// <summary>EF Core (SQLite) implementation of <see cref="IPendingCommandStore"/>.</summary>
public sealed class SqlitePendingCommandStore : IPendingCommandStore
{
    private readonly IDbContextFactory<SyncStateDbContext> _factory;

    public SqlitePendingCommandStore(IDbContextFactory<SyncStateDbContext> factory) => _factory = factory;

    public async Task<long> AddAsync(PendingCommandType type, string? payload, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var command = new PendingCommand { Type = type, Payload = payload };
        db.PendingCommands.Add(command);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return command.Id;
    }

    public async Task<IReadOnlyList<PendingCommand>> GetPendingAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.PendingCommands
            .Where(c => c.ProcessedUtc == null)
            .OrderBy(c => c.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task MarkProcessedAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var command = await db.PendingCommands.FindAsync(new object[] { id }, cancellationToken).ConfigureAwait(false);

        if (command is not null)
        {
            command.ProcessedUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
