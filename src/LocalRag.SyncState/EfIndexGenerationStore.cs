using System.Globalization;
using LocalRag.Shared;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfIndexGenerationStore(IDbContextFactory<SyncStateDbContext> contextFactory)
    : IIndexGenerationStore
{
    private const string SettingKey = "VectorIndexGeneration";

    public async Task<long> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var value = await db.AdminSettings.AsNoTracking()
            .Where(setting => setting.Key == SettingKey)
            .Select(setting => setting.Value)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (value is null)
        {
            return 0;
        }

        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var generation) || generation < 0)
        {
            throw new InvalidOperationException("The persisted vector index generation is invalid.");
        }

        return generation;
    }

    public async Task<long> AdvanceAsync(long expectedCurrent, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedCurrent);
        var next = checked(expectedCurrent + 1);
        var expectedValue = expectedCurrent.ToString(CultureInfo.InvariantCulture);
        var nextValue = next.ToString(CultureInfo.InvariantCulture);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "AdminSettings"
            SET "Value" = {nextValue}
            WHERE "Key" = {SettingKey} AND "Value" = {expectedValue}
            """, cancellationToken).ConfigureAwait(false);
        if (updated == 1)
        {
            return next;
        }

        if (expectedCurrent == 0)
        {
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "AdminSettings" ("Key", "Value")
                VALUES ({SettingKey}, {nextValue})
                ON CONFLICT ("Key") DO NOTHING
                """, cancellationToken).ConfigureAwait(false);
            if (inserted == 1)
            {
                return next;
            }
        }

        throw new InvalidOperationException("The vector index generation changed while a reset was being applied.");
    }
}
