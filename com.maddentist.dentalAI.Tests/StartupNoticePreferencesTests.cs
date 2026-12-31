using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="StartupNoticePreferences"/> first-launch display rules,
/// persistent "Don't show again" opt-out/re-enable toggles, and versioned re-prompting behavior.
/// </summary>
public sealed class StartupNoticePreferencesTests
{
    /// <summary>In-memory test double for <see cref="IAppSettingsService"/> avoiding browser/OS persistence.</summary>
    private sealed class InMemorySettingsService : IAppSettingsService
    {
        /// <summary>Backing dictionary storing persisted key/value pairs in memory.</summary>
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        /// <inheritdoc />
        public Task<string?> GetAsync(string key) =>
            Task.FromResult(_values.TryGetValue(key, out var value) ? value : null);

        /// <inheritdoc />
        public Task SetAsync(string key, string value)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Verifies that a brand-new installation with no saved settings displays the startup clinical disclaimer.
    /// </summary>
    [Fact]
    public async Task ShouldShowOnLaunchAsync_ReturnsTrue_WhenUnset()
    {
        var settings = new InMemorySettingsService();

        var shouldShow = await StartupNoticePreferences.ShouldShowOnLaunchAsync(settings);

        Assert.True(shouldShow);
    }

    /// <summary>
    /// Verifies that saving <c>dontShowAgain: true</c> suppresses future automatic startup display,
    /// and saving <c>dontShowAgain: false</c> re-enables display on the next launch.
    /// </summary>
    [Fact]
    public async Task SaveDontShowAgainAsync_TogglesStartupDisplayPersistence()
    {
        var settings = new InMemorySettingsService();

        // Dismiss the notice for future launches.
        await StartupNoticePreferences.SaveDontShowAgainAsync(settings, dontShowAgain: true);
        Assert.False(await StartupNoticePreferences.ShouldShowOnLaunchAsync(settings));

        // Re-enable the startup notice (e.g., by unchecking the box inside the Info dialog).
        await StartupNoticePreferences.SaveDontShowAgainAsync(settings, dontShowAgain: false);
        Assert.True(await StartupNoticePreferences.ShouldShowOnLaunchAsync(settings));
    }

    /// <summary>
    /// Verifies that an outdated or unrecognized stored version token still prompts the user
    /// so future legal/regulatory notice updates are never silently skipped.
    /// </summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("show", false)]
    [InlineData("v0", false)]
    [InlineData("v1", true)]
    [InlineData("  V1  ", true)]
    public void IsDismissedValue_MatchesOnlyCurrentNoticeVersion(string? storedValue, bool expectedDismissed)
    {
        Assert.Equal(expectedDismissed, StartupNoticePreferences.IsDismissedValue(storedValue));
    }
}
