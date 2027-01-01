using System.Globalization;
using System.Runtime.InteropServices;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Zero-PHI hardware and runtime capability snapshot returned by <c>appInterop.getHardwareDiagnostics</c>.
/// </summary>
public sealed record HardwareDiagnosticsSnapshot
{
    /// <summary>Logical CPU thread count from <c>navigator.hardwareConcurrency</c>, when exposed.</summary>
    public int? CpuCores { get; init; }

    /// <summary>Approximate system memory in GiB from <c>navigator.deviceMemory</c>, when exposed.</summary>
    public double? RamGb { get; init; }

    /// <summary>True when <c>navigator.gpu</c> (WebGPU) is available.</summary>
    public bool SupportsWebGpu { get; init; }

    /// <summary>True when 128-bit WebAssembly SIMD is supported.</summary>
    public bool SupportsWasmSimd { get; init; }

    /// <summary>Unmasked GPU vendor string from WebGL debug renderer info, when available.</summary>
    public string? GpuVendor { get; init; }

    /// <summary>Unmasked GPU renderer string from WebGL debug renderer info, when available.</summary>
    public string? GpuRenderer { get; init; }

    /// <summary>Raw browser User-Agent string (summarized to a short engine token before upload).</summary>
    public string? UserAgent { get; init; }

    /// <summary>Reported OS platform name (e.g. <c>Windows</c>, <c>macOS</c>, <c>Linux</c>).</summary>
    public string? Platform { get; init; }

    /// <summary>Reported OS version string from User-Agent Client Hints, when available.</summary>
    public string? OsVersion { get; init; }

    /// <summary>Reported CPU architecture (e.g. <c>x86</c>, <c>arm</c>), when available.</summary>
    public string? Architecture { get; init; }
}

/// <summary>
/// Builds a compact, strictly zero-PHI property dictionary describing inference performance,
/// app variant, model version, and available CPU/GPU/RAM/OS metadata.
/// Honors the telemetry Worker limits (max 16 properties, key &lt;= 40 chars, value &lt;= 80 chars).
/// </summary>
public static class InferenceTelemetryBuilder
{
    /// <summary>Maximum number of scalar properties accepted by the telemetry Worker per event.</summary>
    public const int MaxProperties = 16;

    /// <summary>Maximum character length per property value accepted by the telemetry Worker.</summary>
    public const int MaxValueLength = 80;

    /// <summary>
    /// Builds the sanitized <c>inference_completed</c> properties dictionary.
    /// </summary>
    /// <param name="appVariant">App host variant (<c>winui</c> or <c>wasm</c>).</param>
    /// <param name="aiModelVersion">Numeric AI model version (<c>xx</c> from <c>xx.yy.zzzz</c>).</param>
    /// <param name="pipelineMode">Inference pipeline mode (e.g. <c>two_stage_crop</c> or <c>dual_seg</c>).</param>
    /// <param name="teethPresent">Number of detected teeth present on the radiograph.</param>
    /// <param name="imageWidth">Input radiograph width in pixels.</param>
    /// <param name="imageHeight">Input radiograph height in pixels.</param>
    /// <param name="hardware">Optional browser/WebView2 hardware snapshot.</param>
    /// <param name="appVersion">Optional full app version string (<c>xx.yy.zzzz</c>).</param>
    /// <param name="osDescription">Optional .NET runtime OS description override (for unit testing).</param>
    /// <param name="processArch">Optional .NET process architecture override (for unit testing).</param>
    /// <returns>Bounded dictionary ready for <c>RemoteTelemetryEvent.Properties</c>.</returns>
    public static IReadOnlyDictionary<string, string> BuildProperties(
        string appVariant,
        int aiModelVersion,
        string? pipelineMode,
        int teethPresent,
        int imageWidth,
        int imageHeight,
        HardwareDiagnosticsSnapshot? hardware,
        string? appVersion = null,
        string? osDescription = null,
        string? processArch = null)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);

        AddIfValid(props, "variant", appVariant.Trim().ToLowerInvariant());
        AddIfValid(props, "ai_ver", aiModelVersion.ToString(CultureInfo.InvariantCulture));
        AddIfValid(props, "app_ver", appVersion);
        AddIfValid(props, "pipeline", pipelineMode);
        AddIfValid(props, "teeth_present", teethPresent.ToString(CultureInfo.InvariantCulture));

        if (imageWidth > 0 && imageHeight > 0)
        {
            AddIfValid(props, "image_size", $"{imageWidth}x{imageHeight}");
        }

        var execProvider = hardware is null
            ? "unknown"
            : (hardware.SupportsWebGpu ? "webgpu" : "wasm");
        AddIfValid(props, "provider", execProvider);

        if (hardware is not null)
        {
            if (hardware.CpuCores is > 0)
            {
                AddIfValid(props, "cpu_cores", hardware.CpuCores.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (hardware.RamGb is > 0)
            {
                AddIfValid(props, "ram_gb", hardware.RamGb.Value.ToString("0.#", CultureInfo.InvariantCulture));
            }

            AddIfValid(props, "wasm_simd", hardware.SupportsWasmSimd ? "true" : "false");
            AddIfValid(props, "gpu", hardware.GpuRenderer ?? hardware.GpuVendor);
            AddIfValid(props, "gpu_vendor", hardware.GpuVendor);
            AddIfValid(props, "engine", SummarizeBrowserEngine(hardware.UserAgent));
        }

        var arch = !string.IsNullOrWhiteSpace(processArch)
            ? processArch
            : (!string.IsNullOrWhiteSpace(hardware?.Architecture)
                ? hardware.Architecture
                : RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant());
        AddIfValid(props, "cpu_arch", arch);

        var osDetail = !string.IsNullOrWhiteSpace(osDescription)
            ? osDescription
            : (!string.IsNullOrWhiteSpace(hardware?.Platform)
                ? (string.IsNullOrWhiteSpace(hardware.OsVersion)
                    ? hardware.Platform
                    : $"{hardware.Platform} {hardware.OsVersion}")
                : RuntimeInformation.OSDescription);
        AddIfValid(props, "os_detail", osDetail);

        return props;
    }

    /// <summary>
    /// Extracts a compact browser engine token (e.g. <c>Edge/134</c>, <c>Chrome/134</c>, <c>Firefox/135</c>)
    /// without sending the full User-Agent string.
    /// </summary>
    /// <param name="userAgent">Raw User-Agent header value.</param>
    /// <returns>Short engine token, or <c>null</c> when unavailable.</returns>
    public static string? SummarizeBrowserEngine(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return null;
        }

        ReadOnlySpan<(string Token, string Label)> patterns =
        [
            ("Edg/", "Edge"),
            ("OPR/", "Opera"),
            ("Firefox/", "Firefox"),
            ("Chrome/", "Chrome"),
            ("Version/", "Safari")
        ];

        foreach (var (token, label) in patterns)
        {
            var idx = userAgent.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                continue;
            }

            var start = idx + token.Length;
            var end = start;
            while (end < userAgent.Length && (char.IsDigit(userAgent[end]) || userAgent[end] == '.'))
            {
                end++;
            }

            if (end > start)
            {
                var fullVer = userAgent[start..end];
                var dot = fullVer.IndexOf('.', StringComparison.Ordinal);
                var major = dot > 0 ? fullVer[..dot] : fullVer;
                return $"{label}/{major}";
            }
        }

        return null;
    }

    private static void AddIfValid(Dictionary<string, string> props, string key, string? value)
    {
        if (props.Count >= MaxProperties || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var trimmed = value.Trim();
        props[key] = trimmed.Length > MaxValueLength ? trimmed[..MaxValueLength] : trimmed;
    }
}
