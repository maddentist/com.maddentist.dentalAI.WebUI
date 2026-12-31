using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.WebUI;

/// <summary>
/// No-op WebAssembly implementation of <see cref="IAppUpdateService"/>.
/// Browser clients always load the latest deployed bundle directly from the host server,
/// so Inno Setup self-updating is exclusive to the WinUI 3 Windows desktop host.
/// </summary>
public sealed class WebAppUpdateService : IAppUpdateService
{
    /// <inheritdoc />
    public bool SupportsSelfUpdate => false;

    /// <inheritdoc />
    public string TargetRuntimeId => "browser-wasm";

    /// <inheritdoc />
    public Task<AppUpdateCheckResult> CheckForUpdateAsync(
        AppVersionInfo currentVersion,
        bool manualCheck,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AppUpdateCheckResult(AppUpdateCheckStatus.NotSupportedOnHost));

    /// <inheritdoc />
    public Task<bool> ShouldAutoNotifyAsync(AppVersionInfo currentVersion, AppUpdateInfo update) =>
        Task.FromResult(false);

    /// <inheritdoc />
    public Task SkipVersionAsync(string fullVersion) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<ShareExportResult> DownloadAndInstallAsync(
        AppUpdateInfo update,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ShareExportResult(false, Cancelled: false, Detail: "Self-update is only supported on the WinUI desktop app."));
}
