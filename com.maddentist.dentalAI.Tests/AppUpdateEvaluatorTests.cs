using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="AppUpdateEvaluator"/> version parsing, <c>xx.yy.zzzz</c> ordering,
/// AI-model-only automatic startup notification policy, skipped-version suppression, GitHub Releases
/// JSON parsing, <c>update-manifest.json</c> SHA-256 matching, and architecture asset selection.
/// </summary>
public sealed class AppUpdateEvaluatorTests
{
    /// <summary>Sample SHA-256 hex digest for testing manifest and GitHub asset verification.</summary>
    private const string SampleSha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    /// <summary>Verifies parsing of common GitHub release version tag formats into <see cref="AppVersionInfo"/>.</summary>
    [Theory]
    [InlineData("v14.00.0150", 14, 0, 150)]
    [InlineData("13.09.0133", 13, 9, 133)]
    [InlineData("v15.2", 15, 2, 0)]
    public void TryParseVersionTag_ParsesValidTags(string raw, int expectedAi, int expectedUi, int expectedBuild)
    {
        var parsed = AppUpdateEvaluator.TryParseVersionTag(raw);
        Assert.NotNull(parsed);
        Assert.Equal(expectedAi, parsed!.AiVersion);
        Assert.Equal(expectedUi, parsed.UiVersion);
        Assert.Equal(expectedBuild, parsed.BuildNumber);
    }

    /// <summary>
    /// Verifies that automatic startup notifications fire ONLY when <c>xx</c> (AI model version)
    /// increases and the remote version has not been skipped.
    /// </summary>
    [Fact]
    public void ShouldAutoNotify_TriggersOnlyOnAiModelUpgradeAndRespectsSkip()
    {
        var current = new AppVersionInfo(13, 9, 130, "", "");
        var uiOnlyUpgrade = new AppVersionInfo(13, 10, 140, "", "");
        var buildOnlyUpgrade = new AppVersionInfo(13, 9, 135, "", "");
        var aiModelUpgrade = new AppVersionInfo(14, 0, 150, "", "");

        // UI-only and build-only releases are available via manual check, NOT automatic startup prompt.
        Assert.False(AppUpdateEvaluator.ShouldAutoNotify(current, uiOnlyUpgrade, skippedFullVersion: null));
        Assert.False(AppUpdateEvaluator.ShouldAutoNotify(current, buildOnlyUpgrade, skippedFullVersion: null));

        // AI model upgrade triggers automatic notification unless skipped.
        Assert.True(AppUpdateEvaluator.ShouldAutoNotify(current, aiModelUpgrade, skippedFullVersion: null));
        Assert.False(AppUpdateEvaluator.ShouldAutoNotify(current, aiModelUpgrade, skippedFullVersion: "14.00.0150"));
        Assert.True(AppUpdateEvaluator.ShouldAutoNotify(current, aiModelUpgrade, skippedFullVersion: "13.09.0130"));
    }

    /// <summary>
    /// Verifies that <see cref="AppUpdateEvaluator.EvaluateGitHubRelease"/> matches the exact Windows
    /// architecture Inno Setup <c>.exe</c>, resolves SHA-256 from <c>update-manifest.json</c>, and sets
    /// <see cref="AppUpdateInfo.IsModelUpdate"/> accurately.
    /// </summary>
    [Fact]
    public void EvaluateGitHubRelease_MatchesArchitectureAndManifestSha256()
    {
        var current = new AppVersionInfo(13, 9, 130, "", "");
        var releaseJson = $$"""
            {
              "tag_name": "v14.00.0150",
              "name": "DentalAI v14.00.0150",
              "html_url": "https://github.com/maddentist/com.maddentist.dentalAI.WebUI/releases/tag/v14.00.0150",
              "body": "New Kaggle AI model v14 with improved caries recall.",
              "draft": false,
              "prerelease": false,
              "published_at": "2026-12-31T15:00:00Z",
              "assets": [
                {
                  "name": "update-manifest.json",
                  "size": 312,
                  "browser_download_url": "https://github.com/maddentist/com.maddentist.dentalAI.WebUI/releases/download/v14.00.0150/update-manifest.json"
                },
                {
                  "name": "DentalAI-Setup-v14.00.0150-win-x64.exe",
                  "size": 150000000,
                  "browser_download_url": "https://github.com/maddentist/com.maddentist.dentalAI.WebUI/releases/download/v14.00.0150/DentalAI-Setup-v14.00.0150-win-x64.exe"
                },
                {
                  "name": "DentalAI-Setup-v14.00.0150-win-arm64.exe",
                  "size": 148000000,
                  "browser_download_url": "https://github.com/maddentist/com.maddentist.dentalAI.WebUI/releases/download/v14.00.0150/DentalAI-Setup-v14.00.0150-win-arm64.exe"
                }
              ]
            }
            """;

        var manifestJson = $$"""
            {
              "version": "14.00.0150",
              "assets": {
                "win-arm64": {
                  "fileName": "DentalAI-Setup-v14.00.0150-win-arm64.exe",
                  "sha256": "{{SampleSha256}}",
                  "sizeBytes": 148000000
                }
              }
            }
            """;

        Assert.Equal(
            "https://github.com/maddentist/com.maddentist.dentalAI.WebUI/releases/download/v14.00.0150/update-manifest.json",
            AppUpdateEvaluator.FindManifestDownloadUrl(releaseJson));

        var result = AppUpdateEvaluator.EvaluateGitHubRelease(releaseJson, manifestJson, current, "win-arm64");
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.NotNull(result.AvailableUpdate);
        Assert.Equal("14.00.0150", result.AvailableUpdate!.Version.FullVersion);
        Assert.Equal("DentalAI-Setup-v14.00.0150-win-arm64.exe", result.AvailableUpdate.InstallerFileName);
        Assert.Equal(SampleSha256, result.AvailableUpdate.ExpectedSha256);
        Assert.True(result.AvailableUpdate.IsModelUpdate);

        // Same version evaluates as UpToDate.
        var upToDate = AppUpdateEvaluator.EvaluateGitHubRelease(releaseJson, manifestJson, result.AvailableUpdate.Version, "win-arm64");
        Assert.Equal(AppUpdateCheckStatus.UpToDate, upToDate.Status);
    }

    /// <summary>
    /// Verifies that GitHub's native asset <c>digest: "sha256:..."</c> field is picked up even without
    /// a companion <c>update-manifest.json</c>, and that draft/prerelease payloads are ignored.
    /// </summary>
    [Fact]
    public void EvaluateGitHubRelease_SupportsNativeGitHubDigestAndIgnoresPrereleases()
    {
        var current = new AppVersionInfo(13, 9, 130, "", "");
        var uiReleaseJson = $$"""
            {
              "tag_name": "v13.10.0140",
              "html_url": "https://github.com/maddentist/com.maddentist.dentalAI.WebUI/releases/tag/v13.10.0140",
              "draft": false,
              "prerelease": false,
              "assets": [
                {
                  "name": "DentalAI-Setup-v13.10.0140-win-x64.exe",
                  "size": 140000000,
                  "digest": "sha256:{{SampleSha256.ToUpperInvariant()}}",
                  "browser_download_url": "https://github.com/maddentist/com.maddentist.dentalAI.WebUI/releases/download/v13.10.0140/DentalAI-Setup-v13.10.0140-win-x64.exe"
                }
              ]
            }
            """;

        var uiResult = AppUpdateEvaluator.EvaluateGitHubRelease(uiReleaseJson, null, current, "win-x64");
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, uiResult.Status);
        Assert.NotNull(uiResult.AvailableUpdate);
        Assert.False(uiResult.AvailableUpdate!.IsModelUpdate);
        Assert.Equal(SampleSha256, uiResult.AvailableUpdate.ExpectedSha256);

        var prereleaseJson = uiReleaseJson.Replace("\"prerelease\": false", "\"prerelease\": true", StringComparison.Ordinal);
        var preResult = AppUpdateEvaluator.EvaluateGitHubRelease(prereleaseJson, null, current, "win-x64");
        Assert.Equal(AppUpdateCheckStatus.UpToDate, preResult.Status);
    }
}
