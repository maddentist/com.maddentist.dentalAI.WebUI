using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for <see cref="ClientIdentityPreferences"/> verifying first-run UUID generation and persistence.
/// </summary>
public sealed class ClientIdentityPreferencesTests
{
    [Fact]
    public async Task GetOrCreateClientIdAsync_GeneratesOnceAndReusesPersistedValue()
    {
        var store = new InMemorySettings();

        var first = await ClientIdentityPreferences.GetOrCreateClientIdAsync(store);
        var second = await ClientIdentityPreferences.GetOrCreateClientIdAsync(store);

        Assert.True(Guid.TryParse(first, out _));
        Assert.Equal(first, second);
    }

    private sealed class InMemorySettings : IAppSettingsService
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.TryGetValue(key, out var v) ? v : null);
        public Task SetAsync(string key, string value)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }
    }
}
