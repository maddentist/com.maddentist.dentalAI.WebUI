using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Cross-platform application update service for checking GitHub Releases, enforcing the AI-model
/// automatic notification policy, downloading per-user Inno Setup installers with SHA-256 verification,
/// and launching silent in-place upgrades on WinUI 3 desktop.
/// </summary>
public interface IAppUpdateService
{
    /// <summary>
    /// <c>true</c> on the WinUI 3 Windows desktop host; <c>false</c> on Blazor WebAssembly.
    /// </summary>
    bool SupportsSelfUpdate { get; }

    /// <summary>
    /// Target Windows runtime identifier (<c>"win-x64"</c> or <c>"win-arm64"</c>) matched against GitHub Release assets.
    /// </summary>
    string TargetRuntimeId { get; }

    /// <summary>
    /// Queries GitHub Releases for the latest published DentalAI release and compares it against <paramref name="currentVersion"/>.
    /// Never throws when offline; returns <see cref="AppUpdateCheckStatus.OfflineOrUnavailable"/> cleanly.
    /// </summary>
    /// <param name="currentVersion">Running DentalAI <c>xx.yy.zzzz</c> version.</param>
    /// <param name="manualCheck"><c>true</c> when triggered explicitly by the user (uses a slightly longer timeout).</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    Task<AppUpdateCheckResult> CheckForUpdateAsync(
        AppVersionInfo currentVersion,
        bool manualCheck,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates whether an automatic startup prompt should be shown for <paramref name="update"/>
    /// (requires AI model <c>xx</c> upgrade and not previously skipped).
    /// </summary>
    /// <param name="currentVersion">Running DentalAI version.</param>
    /// <param name="update">Available remote release metadata.</param>
    Task<bool> ShouldAutoNotifyAsync(AppVersionInfo currentVersion, AppUpdateInfo update);

    /// <summary>
    /// Persists <paramref name="fullVersion"/> as skipped so automatic startup prompts do not repeat for that release.
    /// </summary>
    /// <param name="fullVersion"><c>xx.yy.zzzz</c> version string to skip.</param>
    Task SkipVersionAsync(string fullVersion);

    /// <summary>
    /// Downloads the per-user Inno Setup installer for <paramref name="update"/>, verifies its PE header
    /// and SHA-256 checksum (when supplied), launches it silently with <c>/CLOSEAPPLICATIONS /RESTARTAPPLICATIONS</c>,
    /// and quits the current DentalAI instance so the upgrade completes seamlessly.
    /// </summary>
    /// <param name="update">Release metadata and download URL.</param>
    /// <param name="progress">Optional progress callback reporting downloaded bytes and percentage.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    Task<ShareExportResult> DownloadAndInstallAsync(
        AppUpdateInfo update,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
