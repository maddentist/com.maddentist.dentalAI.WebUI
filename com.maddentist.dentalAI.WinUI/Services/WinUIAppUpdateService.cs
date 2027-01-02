using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Native Windows WinUI 3 implementation of <see cref="IAppUpdateService"/> backed by GitHub Releases
/// and per-user Inno Setup 6 installers. Safe for 100% offline clinic workstations (network failures
/// return <see cref="AppUpdateCheckStatus.OfflineOrUnavailable"/> silently without exceptions).
/// </summary>
public sealed class WinUIAppUpdateService : IAppUpdateService, IDisposable
{
    /// <summary>Shared HTTP client configured with GitHub REST API headers for release checks and installer downloads.</summary>
    private readonly HttpClient _http;

    /// <summary>Host settings store used to persist skipped remote release versions.</summary>
    private readonly IAppSettingsService _settings;

    /// <summary>Initializes the WinUI GitHub Releases updater service.</summary>
    /// <param name="settings">Persistent settings service for skipped-version preferences.</param>
    public WinUIAppUpdateService(IAppSettingsService settings)
    {
        _settings = settings;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DentalAI", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <inheritdoc />
    public bool SupportsSelfUpdate => true;

    /// <inheritdoc />
    public string TargetRuntimeId =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    /// <inheritdoc />
    public async Task<AppUpdateCheckResult> CheckForUpdateAsync(
        AppVersionInfo currentVersion,
        bool manualCheck,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(manualCheck ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(8));

        try
        {
            // Step 1: Query GitHub Releases latest endpoint for this repository.
            using var response = await _http.GetAsync(AppUpdateEvaluator.LatestReleaseApiUrl, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new AppUpdateCheckResult(
                    AppUpdateCheckStatus.OfflineOrUnavailable,
                    ErrorDetail: $"HTTP {(int)response.StatusCode}");
            }

            var releaseJson = await response.Content.ReadAsStringAsync(timeoutCts.Token);

            // Step 2: If update-manifest.json is attached to the release, fetch it for authoritative SHA-256 digests.
            string? manifestJson = null;
            var manifestUrl = AppUpdateEvaluator.FindManifestDownloadUrl(releaseJson);
            if (!string.IsNullOrWhiteSpace(manifestUrl))
            {
                try
                {
                    using var manifestResp = await _http.GetAsync(manifestUrl, timeoutCts.Token);
                    if (manifestResp.IsSuccessStatusCode)
                    {
                        manifestJson = await manifestResp.Content.ReadAsStringAsync(timeoutCts.Token);
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
                {
                    DentalExceptionTelemetry.RecordWarning(nameof(WinUIAppUpdateService), "fetch_update_manifest", ex);
                    // Proceed with GitHub release asset metadata alone if manifest fetch fails.
                    manifestJson = null;
                }
            }

            // Step 3: Evaluate version ordering, AI-model upgrade flag, and architecture-matched Inno Setup .exe.
            var effectiveVersion = currentVersion;
#if DEBUG
            // Allow developers to preview the real GitHub Release dialog and download progress in Debug builds
            // via debug.local.json ("forceUpdateCheck": true) or DENTALAI_DEBUG_FORCE_UPDATE=1.
            if (IsDebugForceUpdateEnabled())
            {
                effectiveVersion = new AppVersionInfo(0, 0, 0, string.Empty, string.Empty);
            }
#endif
            return AppUpdateEvaluator.EvaluateGitHubRelease(
                releaseJson,
                manifestJson,
                effectiveVersion,
                TargetRuntimeId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AppUpdateCheckResult(AppUpdateCheckStatus.OfflineOrUnavailable, ErrorDetail: "Cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WinUIAppUpdateService), "check_for_update", ex);
            return new AppUpdateCheckResult(AppUpdateCheckStatus.OfflineOrUnavailable, ErrorDetail: ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<bool> ShouldAutoNotifyAsync(AppVersionInfo currentVersion, AppUpdateInfo update)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);
        ArgumentNullException.ThrowIfNull(update);

        var skipped = await _settings.GetAsync(AppUpdateEvaluator.SkippedVersionSettingKey);
        return AppUpdateEvaluator.ShouldAutoNotify(currentVersion, update.Version, skipped);
    }

    /// <inheritdoc />
    public Task SkipVersionAsync(string fullVersion) =>
        _settings.SetAsync(AppUpdateEvaluator.SkippedVersionSettingKey, fullVersion);

    /// <inheritdoc />
    public async Task<ShareExportResult> DownloadAndInstallAsync(
        AppUpdateInfo update,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (!update.DownloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return new ShareExportResult(false, Cancelled: false, Detail: "Refused non-HTTPS update download URL.");
        }

        var updatesDir = Path.Combine(FileSystem.CacheDirectory, "updates");
        Directory.CreateDirectory(updatesDir);

        var safeFileName = Path.GetFileName(update.InstallerFileName);
        if (string.IsNullOrWhiteSpace(safeFileName) || !safeFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            safeFileName = $"DentalAI-Setup-v{update.Version.FullVersion}-{TargetRuntimeId}.exe";
        }

        var targetPath = Path.Combine(updatesDir, safeFileName);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.part";

        try
        {
            // Step 1: Stream the Inno Setup installer to a unique temp file while computing SHA-256 and reporting progress.
            using var response = await _http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? (update.SizeBytes > 0 ? update.SizeBytes : (long?)null);
            long received = 0;

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    sha.AppendData(buffer, 0, read);
                    received += read;

                    double? pct = totalBytes is > 0
                        ? Math.Min(100.0, (received * 100.0) / totalBytes.Value)
                        : null;
                    progress?.Report(new AppUpdateDownloadProgress(received, totalBytes, pct));
                }
            }

            // Step 2: Verify Windows PE header ("MZ") so an error HTML page can never be executed.
            var header = new byte[2];
            await using (var checkStream = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (await checkStream.ReadAsync(header, cancellationToken) < 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                {
                    TryDeleteFile(tempPath);
                    return new ShareExportResult(false, Cancelled: false, Detail: "Downloaded file is not a valid Windows executable.");
                }
            }

            // Step 3: Verify SHA-256 integrity whenever an expected digest was published in the manifest or GitHub release.
            var actualSha256 = Convert.ToHexStringLower(sha.GetHashAndReset());
            if (!string.IsNullOrWhiteSpace(update.ExpectedSha256)
                && !string.Equals(actualSha256, update.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(tempPath);
                return new ShareExportResult(false, Cancelled: false, Detail: "Installer SHA-256 checksum verification failed.");
            }

            // Move verified installer into its final cache path atomically.
            File.Move(tempPath, targetPath, overwrite: true);

            // Step 4: Launch the per-user Inno Setup installer silently and quit this process so files upgrade cleanly.
            var psi = new ProcessStartInfo
            {
                FileName = targetPath,
                Arguments = "/SP- /SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                UseShellExecute = true
            };

            var started = Process.Start(psi);
            if (started is null)
            {
                return new ShareExportResult(false, Cancelled: false, Detail: "Could not launch the Inno Setup installer.");
            }

            // Allow UI state to settle briefly, then exit cleanly so Inno Setup replaces binaries and relaunches.
            MainThread.BeginInvokeOnMainThread(() => Application.Current?.Quit());
            return new ShareExportResult(true, Cancelled: false, Detail: targetPath);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            return new ShareExportResult(false, Cancelled: true);
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIAppUpdateService), "download_and_install_update", ex);
            TryDeleteFile(tempPath);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

#if DEBUG
    /// <summary>
    /// Checks whether the Debug-only force-update toggle is enabled via <c>DENTALAI_DEBUG_FORCE_UPDATE=1</c>
    /// or a local gitignored <c>debug.local.json</c> file containing <c>"forceUpdateCheck": true</c>.
    /// </summary>
    private static bool IsDebugForceUpdateEnabled()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("DENTALAI_DEBUG_FORCE_UPDATE"), "1", StringComparison.Ordinal))
        {
            return true;
        }

        // Walk up from AppContext.BaseDirectory so editing com.maddentist.dentalAI.WinUI/debug.local.json takes
        // effect immediately without rebuilding or copying the file to bin/Debug.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
        {
            var configPath = Path.Combine(dir.FullName, "debug.local.json");
            if (!File.Exists(configPath))
            {
                continue;
            }

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(configPath));
                return doc.RootElement.TryGetProperty("forceUpdateCheck", out var flag)
                    && flag.ValueKind == System.Text.Json.JsonValueKind.True;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return false;
            }
        }

        return false;
    }
#endif

    /// <summary>Best-effort temporary file cleanup helper.</summary>
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Ignore locked temp file cleanup errors.
        }
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
