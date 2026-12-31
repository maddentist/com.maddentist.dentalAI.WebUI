using System.Text.RegularExpressions;
using com.maddentist.dentalAI.SharedUI.Generated;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying DentalAI's <c>xx.yy.zzzz</c> version formatting, build-time generated
/// <see cref="AppReleaseManifest"/> integrity, and <see cref="WhatsNewPreferences"/> trigger rules
/// ensuring the What's New dialog appears strictly when <c>xx</c> or <c>yy</c> changes.
/// </summary>
public sealed class AppVersionAndWhatsNewTests
{
    /// <summary>In-memory test double for <see cref="IAppSettingsService"/>.</summary>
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
    /// Verifies canonical zero-padded <c>xx.yy.zzzz</c> and <c>xx.yy</c> string formatting.
    /// </summary>
    [Theory]
    [InlineData(1, 0, 1, "01.00.0001", "01.00")]
    [InlineData(13, 6, 42, "13.06.0042", "13.06")]
    [InlineData(14, 12, 1234, "14.12.1234", "14.12")]
    public void AppVersionInfo_FormatsZeroPaddedXxYyZzzzAndFeatureKey(
        int ai,
        int ui,
        int build,
        string expectedFull,
        string expectedFeature)
    {
        var version = new AppVersionInfo(ai, ui, build, "2026-12-31T00:00:00Z", "abc1234");

        Assert.Equal(expectedFull, version.FullVersion);
        Assert.Equal(expectedFeature, version.FeatureVersion);
    }

    /// <summary>
    /// Verifies that incrementing only <c>zzzz</c> (build number) does NOT re-trigger What's New,
    /// whereas changing <c>xx</c> (AI model), <c>yy</c> (UI features), or both DOES trigger it.
    /// </summary>
    [Fact]
    public async Task WhatsNewPreferences_TriggersOnlyWhenXxOrYyChanges()
    {
        var settings = new InMemorySettingsService();
        var initial = new AppVersionInfo(13, 6, 41, "2026-12-31T00:00:00Z", "a1");

        // First launch: no stored version yet -> show once.
        var (showFirst, kindFirst) = await WhatsNewPreferences.EvaluateLaunchAsync(settings, initial);
        Assert.True(showFirst);
        Assert.Equal(VersionChangeKind.Initial, kindFirst);

        // User dismisses What's New -> persists "13.06".
        await WhatsNewPreferences.MarkSeenAsync(settings, initial);

        // Subsequent build where ONLY zzzz changed (0041 -> 0042 -> 0999) -> MUST NOT show.
        var nextBuild = initial with { BuildNumber = 42 };
        var (showNextBuild, kindNextBuild) = await WhatsNewPreferences.EvaluateLaunchAsync(settings, nextBuild);
        Assert.False(showNextBuild);
        Assert.Equal(VersionChangeKind.Unchanged, kindNextBuild);

        // AI model updated (xx: 13 -> 14) -> MUST show with AiModelUpdated.
        var aiUpdated = new AppVersionInfo(14, 6, 43, "2026-12-31T00:00:00Z", "a2");
        var (showAi, kindAi) = await WhatsNewPreferences.EvaluateLaunchAsync(settings, aiUpdated);
        Assert.True(showAi);
        Assert.Equal(VersionChangeKind.AiModelUpdated, kindAi);

        // UI features updated (yy: 6 -> 7) -> MUST show with UiFeaturesUpdated.
        var uiUpdated = new AppVersionInfo(13, 7, 44, "2026-12-31T00:00:00Z", "a3");
        var (showUi, kindUi) = await WhatsNewPreferences.EvaluateLaunchAsync(settings, uiUpdated);
        Assert.True(showUi);
        Assert.Equal(VersionChangeKind.UiFeaturesUpdated, kindUi);

        // Both AI and UI updated (13.06 -> 14.07) -> MUST show with AiAndUiUpdated.
        var bothUpdated = new AppVersionInfo(14, 7, 45, "2026-12-31T00:00:00Z", "a4");
        var (showBoth, kindBoth) = await WhatsNewPreferences.EvaluateLaunchAsync(settings, bothUpdated);
        Assert.True(showBoth);
        Assert.Equal(VersionChangeKind.AiAndUiUpdated, kindBoth);
    }

    /// <summary>
    /// Verifies that the build-time generated <see cref="AppReleaseManifest"/> produced a valid
    /// <c>xx.yy.zzzz</c> version, bilingual EN/FR explanatory entries, and consolidated maintenance notes.
    /// </summary>
    [Fact]
    public void GeneratedReleaseManifest_HasValidVersionAndBilingualExplanatoryEntries()
    {
        var current = AppReleaseManifest.CurrentVersion;

        Assert.Matches(new Regex(@"^\d{2,}\.\d{2,}\.\d{4,}$"), current.FullVersion);
        Assert.True(current.AiVersion > 0);
        Assert.True(current.UiVersion >= 0);
        Assert.True(current.BuildNumber > 0);
        Assert.NotEmpty(AppReleaseManifest.Releases);

        foreach (var release in AppReleaseManifest.Releases)
        {
            Assert.NotEmpty(release.Items);

            // Maintenance commits should be consolidated into at most one generic entry per release group.
            var maintenanceCount = release.Items.Count(i => i.Category == ChangelogCategory.Maintenance);
            Assert.True(maintenanceCount <= 1, $"Expected <= 1 consolidated maintenance entry in {release.VersionLabel}.");

            foreach (var item in release.Items)
            {
                Assert.False(string.IsNullOrWhiteSpace(item.GetSummary("en")));
                Assert.False(string.IsNullOrWhiteSpace(item.GetSummary("fr")));
            }
        }
    }

    /// <summary>
    /// Verifies that <see cref="ChangelogItem.GetTitle"/> and <see cref="ChangelogItem.GetSummary"/>
    /// switch cleanly between English and French and fall back to English for unknown codes.
    /// </summary>
    [Fact]
    public void ChangelogItem_ResolvesLocalizedTitleAndSummary()
    {
        var item = new ChangelogItem(
            ChangelogCategory.Maintenance,
            "Bug Fixes & Code Quality",
            "Corrections de bugs & qualité du code",
            "Bug fixes and code quality improvements.",
            "Corrections de bugs et amélioration de la qualité du code.",
            "2026-12-31");

        Assert.Equal("Bug Fixes & Code Quality", item.GetTitle("en"));
        Assert.Equal("Corrections de bugs & qualité du code", item.GetTitle("fr"));
        Assert.Equal("Bug fixes and code quality improvements.", item.GetSummary("de"));
        Assert.Equal("Corrections de bugs et amélioration de la qualité du code.", item.GetSummary("FR"));
    }
}
