using LocalRag.SyncState;
using Xunit;

namespace LocalRag.Orchestration.Tests;

/// <summary>Tests for the DB-backed system instruction provider (Phase 8).</summary>
public class SyncStateSystemInstructionProviderTests
{
    [Fact]
    public async Task ReturnsDefault_WhenUnset()
    {
        var provider = new SyncStateSystemInstructionProvider(new FakeAdminSettingsStore());

        var result = await provider.GetCurrentAsync();

        Assert.False(string.IsNullOrWhiteSpace(result.InstructionText));
    }

    [Fact]
    public async Task ReturnsStoredInstruction_WhenSet()
    {
        var store = new FakeAdminSettingsStore();
        store.Values[AdminSettingKeys.SystemInstruction] = "Be concise.";

        var provider = new SyncStateSystemInstructionProvider(store);

        var result = await provider.GetCurrentAsync();

        Assert.Equal("Be concise.", result.InstructionText);
    }

    private sealed class FakeAdminSettingsStore : IAdminSettingsStore
    {
        public Dictionary<string, string> Values { get; } = new();

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(Values.TryGetValue(key, out var value) ? value : null);

        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }

        public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default) =>
            GetAsync(key, cancellationToken);

        public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default) =>
            SetAsync(key, value, cancellationToken);
    }
}
