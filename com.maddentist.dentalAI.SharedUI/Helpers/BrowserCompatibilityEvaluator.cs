using System.Globalization;
using System.Text.RegularExpressions;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Classification of browser compatibility for DentalAI's WebAssembly + ONNX Runtime Web client.
/// </summary>
public enum BrowserSupportStatus
{
    /// <summary>Supported browser engine/version with all required runtime features (WebAssembly, WASM SIMD, Canvas 2D).</summary>
    Supported,

    /// <summary>Recognized browser family (Edge, Chrome, Firefox, Safari/iOS) running below the recommended minimum version.</summary>
    OutdatedBrowser,

    /// <summary>Unrecognized browser family that still passes critical runtime feature probes (advisory warning).</summary>
    UnsupportedBrowser,

    /// <summary>One or more critical web platform capabilities (WebAssembly, WASM SIMD, or Canvas 2D) are missing.</summary>
    MissingCriticalFeatures
}

/// <summary>
/// Raw browser feature-probe snapshot returned from <c>appInterop.probeBrowserCapabilities()</c>.
/// </summary>
/// <param name="IsWebHost"><c>true</c> on Blazor WebAssembly; <c>false</c> on the bundled WinUI 3 desktop host.</param>
/// <param name="UserAgent">Browser <c>navigator.userAgent</c> string.</param>
/// <param name="SupportsWebAssembly">True if <c>WebAssembly.validate</c> is available.</param>
/// <param name="SupportsWasmSimd">True if the 128-bit WASM SIMD probe bytecode validates cleanly.</param>
/// <param name="SupportsCanvas2D">True if HTML5 Canvas 2D rendering context is available.</param>
/// <param name="SupportsIndexedDb">True if IndexedDB is exposed for local study edit persistence.</param>
/// <param name="SupportsWebGpu">True if <c>navigator.gpu</c> is exposed for GPU-accelerated ONNX inference.</param>
/// <param name="SupportsDirectoryPicker">True if File System Access API (<c>showDirectoryPicker</c>) is exposed.</param>
public sealed record BrowserProbeSnapshot(
    bool IsWebHost,
    string UserAgent,
    bool SupportsWebAssembly,
    bool SupportsWasmSimd,
    bool SupportsCanvas2D,
    bool SupportsIndexedDb,
    bool SupportsWebGpu,
    bool SupportsDirectoryPicker);

/// <summary>
/// Structured browser compatibility assessment produced by <see cref="BrowserCompatibilityEvaluator.Evaluate"/>.
/// </summary>
/// <param name="Status">Overall compatibility classification.</param>
/// <param name="BrowserName">Human-readable detected browser name (e.g., <c>"Microsoft Edge"</c>, <c>"Mozilla Firefox"</c>).</param>
/// <param name="MajorVersion">Detected major version number, or <c>null</c> if unknown.</param>
/// <param name="MinimumVersion">Minimum recommended major version for the detected browser family, or <c>null</c> if unrecognized.</param>
/// <param name="IsSupportedBrowserFamily">True when the browser belongs to Edge, Chrome, Firefox, or Safari/iOS WebKit.</param>
/// <param name="MissingFeatures">List of missing critical feature identifiers (empty when all critical features are present).</param>
/// <param name="HasWebGpu">True if WebGPU acceleration is available.</param>
/// <param name="HasDirectoryPicker">True if folder browsing via File System Access API is available.</param>
public sealed record BrowserCompatibilityReport(
    BrowserSupportStatus Status,
    string BrowserName,
    int? MajorVersion,
    int? MinimumVersion,
    bool IsSupportedBrowserFamily,
    IReadOnlyList<string> MissingFeatures,
    bool HasWebGpu,
    bool HasDirectoryPicker);

/// <summary>
/// Pure, unit-testable evaluator verifying that a WebAssembly client browser supports all capabilities
/// required by DentalAI (.NET 11 WebAssembly + ONNX Runtime Web WASM SIMD + Canvas 2D + print/PDF)
/// and meets the recommended minimum versions for Microsoft Edge, Google Chrome, Mozilla Firefox,
/// and Safari / iOS WebKit.
/// </summary>
public static partial class BrowserCompatibilityEvaluator
{
    /// <summary>Minimum recommended Microsoft Edge major version (Chromium WebGPU + modern WASM/CSS).</summary>
    public const int MinEdgeVersion = 113;

    /// <summary>Minimum recommended Google Chrome major version (Chromium WebGPU + modern WASM/CSS).</summary>
    public const int MinChromeVersion = 113;

    /// <summary>Minimum recommended Mozilla Firefox major version (Firefox 115 ESR: full WASM SIMD + @page print rules).</summary>
    public const int MinFirefoxVersion = 115;

    /// <summary>Minimum recommended Safari / iOS WebKit major version (16.4+ for WASM SIMD).</summary>
    public const int MinSafariMajorVersion = 16;

    /// <summary>Minimum recommended Safari / iOS minor version when <see cref="MinSafariMajorVersion"/> is 16.</summary>
    public const int MinSafariMinorVersion = 4;

    /// <summary>
    /// Evaluates a live <see cref="BrowserProbeSnapshot"/> and returns a structured compatibility report.
    /// Always returns <see cref="BrowserSupportStatus.Supported"/> for the native WinUI 3 desktop host.
    /// </summary>
    /// <param name="snapshot">Feature probe and User-Agent snapshot from the host.</param>
    /// <returns>Structured compatibility report driving any startup browser banner.</returns>
    public static BrowserCompatibilityReport Evaluate(BrowserProbeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // Step 1: WinUI 3 desktop bundles Microsoft Edge WebView2 — skip browser checks entirely.
        if (!snapshot.IsWebHost)
        {
            return new BrowserCompatibilityReport(
                Status: BrowserSupportStatus.Supported,
                BrowserName: "WinUI WebView2",
                MajorVersion: null,
                MinimumVersion: null,
                IsSupportedBrowserFamily: true,
                MissingFeatures: [],
                HasWebGpu: snapshot.SupportsWebGpu,
                HasDirectoryPicker: true);
        }

        // Step 2: Check mandatory runtime capabilities first (feature detection takes priority over UA strings).
        var missing = new List<string>(3);
        if (!snapshot.SupportsWebAssembly) missing.Add("WebAssembly");
        if (!snapshot.SupportsWasmSimd) missing.Add("WebAssembly SIMD");
        if (!snapshot.SupportsCanvas2D) missing.Add("Canvas 2D");

        // Step 3: Parse browser engine/family and version from User-Agent.
        var (browserName, major, minor, minMajor, isIosOrSafari, isSupportedFamily) = ParseUserAgent(snapshot.UserAgent);

        if (missing.Count > 0)
        {
            return new BrowserCompatibilityReport(
                Status: BrowserSupportStatus.MissingCriticalFeatures,
                BrowserName: browserName,
                MajorVersion: major,
                MinimumVersion: minMajor,
                IsSupportedBrowserFamily: isSupportedFamily,
                MissingFeatures: missing,
                HasWebGpu: snapshot.SupportsWebGpu,
                HasDirectoryPicker: snapshot.SupportsDirectoryPicker);
        }

        // Step 4: Check whether a recognized browser family meets its minimum recommended version.
        if (isSupportedFamily && major is int detectedMajor && minMajor is int requiredMajor)
        {
            var isTooOld = detectedMajor < requiredMajor
                || (isIosOrSafari && detectedMajor == MinSafariMajorVersion && (minor ?? 0) < MinSafariMinorVersion);

            if (isTooOld)
            {
                return new BrowserCompatibilityReport(
                    Status: BrowserSupportStatus.OutdatedBrowser,
                    BrowserName: browserName,
                    MajorVersion: detectedMajor,
                    MinimumVersion: requiredMajor,
                    IsSupportedBrowserFamily: true,
                    MissingFeatures: [],
                    HasWebGpu: snapshot.SupportsWebGpu,
                    HasDirectoryPicker: snapshot.SupportsDirectoryPicker);
            }

            return new BrowserCompatibilityReport(
                Status: BrowserSupportStatus.Supported,
                BrowserName: browserName,
                MajorVersion: detectedMajor,
                MinimumVersion: requiredMajor,
                IsSupportedBrowserFamily: true,
                MissingFeatures: [],
                HasWebGpu: snapshot.SupportsWebGpu,
                HasDirectoryPicker: snapshot.SupportsDirectoryPicker);
        }

        // Step 5: Unrecognized browser family that still passes WASM SIMD & Canvas 2D — issue a gentle advisory.
        return new BrowserCompatibilityReport(
            Status: BrowserSupportStatus.UnsupportedBrowser,
            BrowserName: browserName,
            MajorVersion: major,
            MinimumVersion: null,
            IsSupportedBrowserFamily: false,
            MissingFeatures: [],
            HasWebGpu: snapshot.SupportsWebGpu,
            HasDirectoryPicker: snapshot.SupportsDirectoryPicker);
    }

    /// <summary>
    /// Parses a browser User-Agent string into its browser family, major/minor version, and minimum target version.
    /// Properly treats iOS browsers (<c>CriOS</c>, <c>FxiOS</c>, <c>EdgiOS</c>, Safari) as iOS WebKit.
    /// </summary>
    private static (string Name, int? Major, int? Minor, int? MinMajor, bool IsIosOrSafari, bool IsSupportedFamily)
        ParseUserAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return ("Unknown browser", null, null, null, false, false);
        }

        // iOS / iPadOS browsers all run on Apple WebKit regardless of wrapper brand (Safari, CriOS, FxiOS, EdgiOS).
        var iosMatch = IosOsVersionRegex().Match(userAgent);
        if (iosMatch.Success)
        {
            var iosMajor = ParseInt(iosMatch.Groups[1].Value);
            var iosMinor = ParseInt(iosMatch.Groups[2].Value);
            return ("iOS Safari (WebKit)", iosMajor, iosMinor, MinSafariMajorVersion, true, true);
        }

        // Microsoft Edge (desktop & Android Chromium Edge)
        var edgeMatch = EdgeVersionRegex().Match(userAgent);
        if (edgeMatch.Success)
        {
            return ("Microsoft Edge", ParseInt(edgeMatch.Groups[1].Value), null, MinEdgeVersion, false, true);
        }

        // Mozilla Firefox (desktop & Android)
        var ffMatch = FirefoxVersionRegex().Match(userAgent);
        if (ffMatch.Success && !userAgent.Contains("Seamonkey/", StringComparison.OrdinalIgnoreCase))
        {
            return ("Mozilla Firefox", ParseInt(ffMatch.Groups[1].Value), null, MinFirefoxVersion, false, true);
        }

        // Reject Opera / Samsung Internet / UC / Brave-masked-less non-target Chromium forks before Chrome check
        if (userAgent.Contains("OPR/", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("Opera", StringComparison.OrdinalIgnoreCase))
        {
            var opMatch = OperaVersionRegex().Match(userAgent);
            return ("Opera", opMatch.Success ? ParseInt(opMatch.Groups[1].Value) : null, null, null, false, false);
        }

        if (userAgent.Contains("SamsungBrowser/", StringComparison.OrdinalIgnoreCase))
        {
            var sbMatch = SamsungVersionRegex().Match(userAgent);
            return ("Samsung Internet", sbMatch.Success ? ParseInt(sbMatch.Groups[1].Value) : null, null, null, false, false);
        }

        // Google Chrome / Chromium (Windows, Linux, macOS, Android)
        var chromeMatch = ChromeVersionRegex().Match(userAgent);
        if (chromeMatch.Success)
        {
            return ("Google Chrome", ParseInt(chromeMatch.Groups[1].Value), null, MinChromeVersion, false, true);
        }

        // Desktop macOS Safari (Safari/ without Chrome/)
        var safariMatch = SafariVersionRegex().Match(userAgent);
        if (safariMatch.Success && userAgent.Contains("Safari/", StringComparison.OrdinalIgnoreCase))
        {
            return (
                "Safari",
                ParseInt(safariMatch.Groups[1].Value),
                ParseInt(safariMatch.Groups[2].Value),
                MinSafariMajorVersion,
                true,
                true);
        }

        return ("Unknown browser", null, null, null, false, false);
    }

    /// <summary>Parses an ASCII decimal version component safely.</summary>
    private static int? ParseInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    [GeneratedRegex(@"OS (\d+)[_.](\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex IosOsVersionRegex();

    [GeneratedRegex(@"EdgA?/(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex EdgeVersionRegex();

    [GeneratedRegex(@"Firefox/(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex FirefoxVersionRegex();

    [GeneratedRegex(@"OPR/(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex OperaVersionRegex();

    [GeneratedRegex(@"SamsungBrowser/(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex SamsungVersionRegex();

    [GeneratedRegex(@"Chrome/(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex ChromeVersionRegex();

    [GeneratedRegex(@"Version/(\d+)\.(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex SafariVersionRegex();
}
