using System.Globalization;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Material 3 modal dialog notifying WinUI desktop users when a newer DentalAI GitHub Release
/// is available (automatically on AI model <c>xx</c> upgrades, or on demand via Check for Updates),
/// streaming the per-user Inno Setup installer with SHA-256 verification and live download progress.
/// </summary>
public partial class AppUpdateDialog
{
    /// <summary>Controls whether the update modal dialog is visible.</summary>
    [Parameter]
    public bool IsOpen { get; set; }

    /// <summary>Currently running DentalAI <c>xx.yy.zzzz</c> version.</summary>
    [Parameter]
    public AppVersionInfo? CurrentVersion { get; set; }

    /// <summary>Available remote GitHub Release installer metadata.</summary>
    [Parameter]
    public AppUpdateInfo? UpdateInfo { get; set; }

    /// <summary>
    /// <c>true</c> when opened automatically on startup for a new AI model version (enables "Skip this version").
    /// </summary>
    [Parameter]
    public bool IsAutoPrompt { get; set; }

    /// <summary>Callback invoked when the user dismisses or defers the update dialog.</summary>
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>True while the Inno Setup installer is downloading and verifying.</summary>
    private bool _isDownloading;

    /// <summary>Current download progress percentage in <c>[0, 100]</c>, if Content-Length is known.</summary>
    private double? _downloadPercent;

    /// <summary>Bytes downloaded so far.</summary>
    private long _bytesReceived;

    /// <summary>Total installer size in bytes, if known.</summary>
    private long? _totalBytes;

    /// <summary>Error banner message shown if downloading, verification, or launch fails.</summary>
    private string? _errorMessage;

    /// <summary>Tracks prior open state to reset error/progress state cleanly on reopen.</summary>
    private bool _wasOpen;

    /// <summary>Tracks the last release notes text parsed into AST blocks.</summary>
    private string? _lastParsedReleaseNotes;

    /// <summary>Cached Markdown AST blocks for the current release notes.</summary>
    private IReadOnlyList<MarkdownBlock> _parsedReleaseNotes = [];

    /// <summary>Cancellation source for an in-flight installer download.</summary>
    private CancellationTokenSource? _downloadCts;

    /// <summary>Guards async progress callbacks after component disposal.</summary>
    private bool _disposed;

    /// <summary>Resets transient status fields whenever the dialog transitions to open and caches parsed release notes.</summary>
    protected override void OnParametersSet()
    {
        if (IsOpen && !_wasOpen)
        {
            _errorMessage = null;
            _downloadPercent = null;
            _bytesReceived = 0;
            _totalBytes = null;
        }

        var notes = UpdateInfo?.ReleaseNotes;
        if (!string.Equals(notes, _lastParsedReleaseNotes, StringComparison.Ordinal))
        {
            _lastParsedReleaseNotes = notes;
            _parsedReleaseNotes = ReleaseNotesMarkdownParser.Parse(notes);
        }

        _wasOpen = IsOpen;
    }

    /// <summary>Downloads, verifies SHA-256, and launches the per-user Inno Setup installer silently.</summary>
    private async Task StartInstallAsync()
    {
        if (UpdateInfo is null || _isDownloading)
        {
            return;
        }

        _errorMessage = null;
        _isDownloading = true;
        _downloadPercent = 0;
        _bytesReceived = 0;
        _totalBytes = UpdateInfo.SizeBytes > 0 ? UpdateInfo.SizeBytes : null;

        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        var lastUiUpdate = DateTime.UtcNow;
        var progress = new Progress<AppUpdateDownloadProgress>(p =>
        {
            _bytesReceived = p.BytesReceived;
            _totalBytes = p.TotalBytes;
            _downloadPercent = p.Percent;

            // Throttle Blazor re-renders to ~10 Hz while streaming large installers.
            var now = DateTime.UtcNow;
            if (!_disposed && ((now - lastUiUpdate).TotalMilliseconds >= 100 || p.Percent >= 100.0))
            {
                lastUiUpdate = now;
                _ = InvokeAsync(StateHasChanged);
            }
        });

        try
        {
            var result = await UpdateService.DownloadAndInstallAsync(UpdateInfo, progress, _downloadCts.Token);
            if (_disposed)
            {
                return;
            }

            if (!result.Succeeded && !result.Cancelled)
            {
                _errorMessage = L.Format("Update_ErrorInstallFailed", result.Detail ?? "Unknown error");
            }
        }
        finally
        {
            _isDownloading = false;
        }
    }

    /// <summary>Cancels an in-flight installer download.</summary>
    private void CancelDownload() => _downloadCts?.Cancel();

    /// <summary>Persists the current remote version as skipped and closes the dialog.</summary>
    private async Task SkipVersionAsync()
    {
        if (UpdateInfo is not null)
        {
            await UpdateService.SkipVersionAsync(UpdateInfo.Version.FullVersion);
        }

        await CloseAsync();
    }

    /// <summary>Dismisses the dialog when not actively downloading.</summary>
    private Task CloseAsync() => _isDownloading ? Task.CompletedTask : OnClose.InvokeAsync();

    /// <summary>Closes the dialog on scrim click when not downloading.</summary>
    private Task OnScrimClickAsync() => _isDownloading ? Task.CompletedTask : CloseAsync();

    /// <summary>Dismisses the dialog on Escape when not downloading.</summary>
    private Task OnDialogKeyDown(KeyboardEventArgs e) =>
        !_isDownloading && string.Equals(e.Key, "Escape", StringComparison.Ordinal)
            ? CloseAsync()
            : Task.CompletedTask;

    /// <summary>Formats a byte size cleanly in megabytes (e.g., <c>"142.5 MB"</c>).</summary>
    private static string FormatMegabytes(long bytes) =>
        bytes <= 0
            ? "—"
            : $"{(bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.CurrentCulture)} MB";

    /// <summary>Cancels any in-flight download and disposes the cancellation token source.</summary>
    public void Dispose()
    {
        _disposed = true;
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
