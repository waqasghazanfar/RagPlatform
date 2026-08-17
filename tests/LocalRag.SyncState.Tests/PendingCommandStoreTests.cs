using Xunit;

namespace LocalRag.SyncState.Tests;

public class PendingCommandStoreTests
{
    [Fact]
    public async Task AddAsync_ThenGetPendingAsync_ReturnsCommand()
    {
        using var db = new TestDb();
        var store = new SqlitePendingCommandStore(db.Factory);

        var id = await store.AddAsync(PendingCommandType.ResetVectorStore, null);

        var command = Assert.Single(await store.GetPendingAsync());
        Assert.Equal(id, command.Id);
        Assert.Equal(PendingCommandType.ResetVectorStore, command.Type);
        Assert.Null(command.ProcessedUtc);
    }

    [Fact]
    public async Task MarkProcessedAsync_RemovesFromPending()
    {
        using var db = new TestDb();
        var store = new SqlitePendingCommandStore(db.Factory);

        var id = await store.AddAsync(PendingCommandType.ReingestFromScratch, null);
        await store.MarkProcessedAsync(id);

        Assert.Empty(await store.GetPendingAsync());
    }

    [Fact]
    public async Task GetPendingAsync_ReturnsInInsertionOrder()
    {
        using var db = new TestDb();
        var store = new SqlitePendingCommandStore(db.Factory);

        await store.AddAsync(PendingCommandType.ResetVectorStore, null);
        await store.AddAsync(PendingCommandType.ReingestFromScratch, null);

        var pending = await store.GetPendingAsync();
        Assert.Equal(2, pending.Count);
        Assert.Equal(PendingCommandType.ResetVectorStore, pending[0].Type);
        Assert.Equal(PendingCommandType.ReingestFromScratch, pending[1].Type);
    }

    [Fact]
    public async Task AddAsync_StoresPayload()
    {
        using var db = new TestDb();
        var store = new SqlitePendingCommandStore(db.Factory);

        await store.AddAsync(PendingCommandType.ReingestFromScratch, "[\"Documents\"]");

        var command = Assert.Single(await store.GetPendingAsync());
        Assert.Equal("[\"Documents\"]", command.Payload);
    }
}
