using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Result status returned by an update check against GitHub Releases.
/// </summary>
public enum AppUpdateCheckStatus
{
    /// <summary>The running DentalAI installation is already on the latest published release (or newer).</summary>
    UpToDate,

    /// <summary>A newer release with a matching Windows architecture Inno Setup installer is available.</summary>
    UpdateAvailable,

    /// <summary>Could not reach GitHub Releases (offline workstation, network restriction, or no published release yet).</summary>
    OfflineOrUnavailable,

    /// <summary>In-app self-update is not applicable on this host (e.g., Blazor WebAssembly).</summary>
    NotSupportedOnHost
}

/// <summary>
/// Metadata describing a newer DentalAI WinUI installer release published on GitHub Releases.
/// </summary>
/// <param name="Version">Parsed <c>xx.yy.zzzz</c> version of the remote release.</param>
/// <param name="TagName">GitHub Release tag (e.g., <c>"v14.00.0150"</c>).</param>
/// <param name="ReleaseUrl">Direct HTML URL of the GitHub Release page.</param>
/// <param name="ReleaseNotes">Markdown/plain-text release notes body from the GitHub Release.</param>
/// <param name="InstallerFileName">Filename of the architecture-matched Inno Setup <c>.exe</c> asset.</param>
/// <param name="DownloadUrl">Direct HTTPS download URL for the Inno Setup <c>.exe</c> asset.</param>
/// <param name="SizeBytes">Expected download size in bytes.</param>
/// <param name="ExpectedSha256">Optional lowercase 64-character SHA-256 hex digest from <c>update-manifest.json</c> or GitHub asset digest.</param>
/// <param name="PublishedAtUtc">UTC timestamp when the GitHub Release was published.</param>
/// <param name="IsModelUpdate"><c>true</c> when the remote release introduces a newer AI model major version (<c>xx</c>).</param>
public sealed record AppUpdateInfo(
    AppVersionInfo Version,
    string TagName,
    string ReleaseUrl,
    string? ReleaseNotes,
    string InstallerFileName,
    string DownloadUrl,
    long SizeBytes,
    string? ExpectedSha256,
    DateTimeOffset? PublishedAtUtc,
    bool IsModelUpdate);

/// <summary>
/// Outcome of checking GitHub Releases for a newer DentalAI version.
/// </summary>
/// <param name="Status">High-level update check outcome.</param>
/// <param name="AvailableUpdate">Populated when <paramref name="Status"/> is <see cref="AppUpdateCheckStatus.UpdateAvailable"/>.</param>
/// <param name="ErrorDetail">Optional diagnostic message when <paramref name="Status"/> is <see cref="AppUpdateCheckStatus.OfflineOrUnavailable"/>.</param>
public sealed record AppUpdateCheckResult(
    AppUpdateCheckStatus Status,
    AppUpdateInfo? AvailableUpdate = null,
    string? ErrorDetail = null);

/// <summary>
/// Progress snapshot reported while downloading an Inno Setup installer executable.
/// </summary>
/// <param name="BytesReceived">Number of bytes written to disk so far.</param>
/// <param name="TotalBytes">Total expected file size in bytes, if known.</param>
/// <param name="Percent">Download percentage in <c>[0, 100]</c>, or <c>null</c> when total size is unknown.</param>
public sealed record AppUpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double? Percent);

/// <summary>
/// Pure, zero-dependency GitHub Releases parser and version-comparison evaluator for DentalAI's
/// WinUI 3 per-user Inno Setup updater.
/// <para>
/// Notification policy:
/// <list type="bullet">
///   <item><description><b>Automatic startup check:</b> prompts only when the AI model version (<c>xx</c>) increases and the release has not been skipped.</description></item>
///   <item><description><b>Manual check:</b> reports any newer release (<c>xx</c>, <c>yy</c>, or <c>zzzz</c>) with a matching architecture installer.</description></item>
/// </list>
/// </para>
/// </summary>
public static partial class AppUpdateEvaluator
{
    /// <summary>Default GitHub repository (<c>owner/repo</c>) hosting DentalAI WinUI Releases.</summary>
    public const string DefaultGitHubRepo = "maddentist/com.maddentist.dentalAI.WebUI";

    /// <summary>GitHub REST API endpoint returning the latest published release for <see cref="DefaultGitHubRepo"/>.</summary>
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{DefaultGitHubRepo}/releases/latest";

    /// <summary>Expected optional manifest asset filename containing authoritative SHA-256 hashes.</summary>
    public const string ManifestAssetFileName = "update-manifest.json";

    /// <summary>Settings key persisting a skipped remote <c>xx.yy.zzzz</c> version string.</summary>
    public const string SkippedVersionSettingKey = "dentalai.update.skippedVersion";

    /// <summary>
    /// Parses a version tag or release name such as <c>"v14.00.0150"</c>, <c>"14.0.150"</c>, or <c>"v14.2"</c>
    /// into an <see cref="AppVersionInfo"/> value.
    /// </summary>
    /// <param name="tagOrName">Raw GitHub release tag or manifest version string.</param>
    /// <returns>Parsed <see cref="AppVersionInfo"/>, or <c>null</c> if no numeric version could be extracted.</returns>
    public static AppVersionInfo? TryParseVersionTag(string? tagOrName)
    {
        if (string.IsNullOrWhiteSpace(tagOrName))
        {
            return null;
        }

        var match = VersionTagRegex().Match(tagOrName.Trim());
        if (!match.Success)
        {
            return null;
        }

        var ai = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var ui = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var build = match.Groups[3].Success
            ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)
            : 0;

        return new AppVersionInfo(ai, ui, build, string.Empty, string.Empty);
    }

    /// <summary>
    /// Compares two <see cref="AppVersionInfo"/> instances in strict <c>(AiVersion, UiVersion, BuildNumber)</c> order.
    /// </summary>
    /// <returns>Positive if <paramref name="candidate"/> is newer than <paramref name="current"/>; 0 if equal; negative if older.</returns>
    public static int CompareVersions(AppVersionInfo candidate, AppVersionInfo current)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(current);

        var aiCmp = candidate.AiVersion.CompareTo(current.AiVersion);
        if (aiCmp != 0) return aiCmp;

        var uiCmp = candidate.UiVersion.CompareTo(current.UiVersion);
        if (uiCmp != 0) return uiCmp;

        return candidate.BuildNumber.CompareTo(current.BuildNumber);
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="candidate"/> introduces a strictly newer AI model version (<c>xx</c>).
    /// </summary>
    public static bool IsModelUpgrade(AppVersionInfo current, AppVersionInfo candidate)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(candidate);
        return candidate.AiVersion > current.AiVersion;
    }

    /// <summary>
    /// Determines whether DentalAI should automatically prompt the user on startup for <paramref name="candidate"/>.
    /// Automatic notifications fire exclusively on AI model upgrades (<c>xx</c> increased) that have not been skipped.
    /// </summary>
    /// <param name="current">Currently running app version.</param>
    /// <param name="candidate">Available remote release version.</param>
    /// <param name="skippedFullVersion">Optional previously skipped <c>xx.yy.zzzz</c> version string.</param>
    public static bool ShouldAutoNotify(AppVersionInfo current, AppVersionInfo candidate, string? skippedFullVersion)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(candidate);

        if (!IsModelUpgrade(current, candidate))
        {
            return false;
        }

        return !string.Equals(skippedFullVersion?.Trim(), candidate.FullVersion, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Extracts the optional <c>update-manifest.json</c> asset download URL from a GitHub Release JSON payload, if attached.
    /// </summary>
    /// <param name="releaseJson">Raw JSON response from GitHub's <c>/releases/latest</c> endpoint.</param>
    /// <returns>HTTPS download URL for <c>update-manifest.json</c>, or <c>null</c> if not present.</returns>
    public static string? FindManifestDownloadUrl(string releaseJson)
    {
        if (string.IsNullOrWhiteSpace(releaseJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(releaseJson);
            if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.Equals(name, ManifestAssetFileName, StringComparison.OrdinalIgnoreCase)
                    && asset.TryGetProperty("browser_download_url", out var urlProp))
                {
                    var url = urlProp.GetString();
                    if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        return url;
                    }
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// Evaluates a GitHub <c>/releases/latest</c> JSON payload (and optional companion <c>update-manifest.json</c>)
    /// against <paramref name="currentVersion"/> and <paramref name="targetRid"/> (<c>"win-x64"</c> or <c>"win-arm64"</c>).
    /// </summary>
    /// <param name="releaseJson">Raw JSON response from GitHub Releases API.</param>
    /// <param name="manifestJson">Optional companion <c>update-manifest.json</c> content containing SHA-256 digests.</param>
    /// <param name="currentVersion">Running DentalAI version.</param>
    /// <param name="targetRid">Target Windows runtime identifier (<c>"win-x64"</c> or <c>"win-arm64"</c>).</param>
    /// <returns>Structured update check result.</returns>
    public static AppUpdateCheckResult EvaluateGitHubRelease(
        string releaseJson,
        string? manifestJson,
        AppVersionInfo currentVersion,
        string targetRid)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);

        if (string.IsNullOrWhiteSpace(releaseJson))
        {
            return new AppUpdateCheckResult(AppUpdateCheckStatus.OfflineOrUnavailable, ErrorDetail: "Empty GitHub release response.");
        }

        try
        {
            using var doc = JsonDocument.Parse(releaseJson);
            var root = doc.RootElement;

            // Ignore draft or prerelease tags.
            if ((root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                || (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True))
            {
                return new AppUpdateCheckResult(AppUpdateCheckStatus.UpToDate);
            }

            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
            var releaseName = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            var releaseUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? string.Empty : string.Empty;
            var releaseNotes = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() : null;

            DateTimeOffset? publishedAt = null;
            if (root.TryGetProperty("published_at", out var pubProp)
                && DateTimeOffset.TryParse(pubProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedPub))
            {
                publishedAt = parsedPub;
            }

            // Parse optional update-manifest.json for authoritative version & SHA-256 per architecture.
            var (manifestVersion, manifestShaByRid, manifestFileByRid) = ParseOptionalManifest(manifestJson);

            var remoteVersion = manifestVersion
                ?? TryParseVersionTag(tagName)
                ?? TryParseVersionTag(releaseName);

            if (remoteVersion is null)
            {
                return new AppUpdateCheckResult(AppUpdateCheckStatus.OfflineOrUnavailable, ErrorDetail: $"Unrecognized release tag format: '{tagName}'.");
            }

            if (CompareVersions(remoteVersion, currentVersion) <= 0)
            {
                return new AppUpdateCheckResult(AppUpdateCheckStatus.UpToDate);
            }

            // Locate the architecture-matched Inno Setup .exe asset on the GitHub Release.
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return new AppUpdateCheckResult(AppUpdateCheckStatus.UpToDate);
            }

            manifestFileByRid.TryGetValue(targetRid, out var expectedManifestFileName);
            manifestShaByRid.TryGetValue(targetRid, out var manifestSha256);

            string? matchedName = null;
            string? matchedUrl = null;
            long matchedSize = 0;
            string? githubAssetSha256 = null;

            foreach (var asset in assets.EnumerateArray())
            {
                var assetName = asset.TryGetProperty("name", out var an) ? an.GetString() : null;
                var assetUrl = asset.TryGetProperty("browser_download_url", out var au) ? au.GetString() : null;
                if (string.IsNullOrWhiteSpace(assetName)
                    || string.IsNullOrWhiteSpace(assetUrl)
                    || !assetUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || !assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var isExactManifestMatch = !string.IsNullOrWhiteSpace(expectedManifestFileName)
                    && string.Equals(assetName, expectedManifestFileName, StringComparison.OrdinalIgnoreCase);
                var isRidMatch = assetName.Contains(targetRid, StringComparison.OrdinalIgnoreCase);

                if (!isExactManifestMatch && !isRidMatch)
                {
                    continue;
                }

                matchedName = assetName;
                matchedUrl = assetUrl;
                matchedSize = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var parsedSz) ? parsedSz : 0;

                // GitHub Releases API may expose `digest: "sha256:<hex>"` natively on release assets.
                if (asset.TryGetProperty("digest", out var digestProp))
                {
                    githubAssetSha256 = NormalizeSha256(digestProp.GetString());
                }

                if (isExactManifestMatch)
                {
                    break;
                }
            }

            if (matchedName is null || matchedUrl is null)
            {
                return new AppUpdateCheckResult(
                    AppUpdateCheckStatus.OfflineOrUnavailable,
                    ErrorDetail: $"No {targetRid} Inno Setup installer found on release '{tagName}'.");
            }

            var resolvedSha = NormalizeSha256(manifestSha256) ?? githubAssetSha256;
            var updateInfo = new AppUpdateInfo(
                Version: remoteVersion,
                TagName: string.IsNullOrWhiteSpace(tagName) ? $"v{remoteVersion.FullVersion}" : tagName,
                ReleaseUrl: releaseUrl,
                ReleaseNotes: string.IsNullOrWhiteSpace(releaseNotes) ? null : releaseNotes.Trim(),
                InstallerFileName: matchedName,
                DownloadUrl: matchedUrl,
                SizeBytes: matchedSize,
                ExpectedSha256: resolvedSha,
                PublishedAtUtc: publishedAt,
                IsModelUpdate: IsModelUpgrade(currentVersion, remoteVersion));

            return new AppUpdateCheckResult(AppUpdateCheckStatus.UpdateAvailable, AvailableUpdate: updateInfo);
        }
        catch (JsonException ex)
        {
            return new AppUpdateCheckResult(AppUpdateCheckStatus.OfflineOrUnavailable, ErrorDetail: ex.Message);
        }
    }

    /// <summary>Parses an optional <c>update-manifest.json</c> payload into version and per-RID SHA-256/filename maps.</summary>
    private static (AppVersionInfo? Version, Dictionary<string, string> ShaByRid, Dictionary<string, string> FileByRid)
        ParseOptionalManifest(string? manifestJson)
    {
        var shaByRid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fileByRid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            return (null, shaByRid, fileByRid);
        }

        try
        {
            using var doc = JsonDocument.Parse(manifestJson);
            var root = doc.RootElement;
            var ver = root.TryGetProperty("version", out var vProp) ? TryParseVersionTag(vProp.GetString()) : null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in assets.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    if (prop.Value.TryGetProperty("sha256", out var shaProp))
                    {
                        var cleanSha = NormalizeSha256(shaProp.GetString());
                        if (cleanSha is not null) shaByRid[prop.Name] = cleanSha;
                    }
                    if (prop.Value.TryGetProperty("fileName", out var fnProp) && !string.IsNullOrWhiteSpace(fnProp.GetString()))
                    {
                        fileByRid[prop.Name] = fnProp.GetString()!;
                    }
                }
            }

            return (ver, shaByRid, fileByRid);
        }
        catch (JsonException)
        {
            return (null, shaByRid, fileByRid);
        }
    }

    /// <summary>Normalizes a SHA-256 hex digest (stripping any optional <c>"sha256:"</c> prefix) if strictly 64 hex chars.</summary>
    public static string? NormalizeSha256(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["sha256:".Length..].Trim();
        }

        return trimmed.Length == 64 && trimmed.All(char.IsAsciiHexDigit)
            ? trimmed.ToLowerInvariant()
            : null;
    }

    [GeneratedRegex(@"v?(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionTagRegex();
}
