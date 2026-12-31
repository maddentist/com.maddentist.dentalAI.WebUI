using com.maddentist.dentalAI.SharedUI.Helpers;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="BrowserCompatibilityEvaluator"/> across WinUI desktop,
/// supported Edge / Chrome / Firefox / iOS Safari versions, outdated browser versions,
/// unrecognized browsers, and missing critical WebAssembly / WASM SIMD / Canvas 2D capabilities.
/// </summary>
public sealed class BrowserCompatibilityEvaluatorTests
{
    /// <summary>
    /// Verifies that the native WinUI 3 desktop host always evaluates as <see cref="BrowserSupportStatus.Supported"/>.
    /// </summary>
    [Fact]
    public void Evaluate_WinUiHost_AlwaysSupported()
    {
        var report = BrowserCompatibilityEvaluator.Evaluate(new BrowserProbeSnapshot(
            IsWebHost: false,
            UserAgent: "",
            SupportsWebAssembly: false,
            SupportsWasmSimd: false,
            SupportsCanvas2D: false,
            SupportsIndexedDb: false,
            SupportsWebGpu: true,
            SupportsDirectoryPicker: false));

        Assert.Equal(BrowserSupportStatus.Supported, report.Status);
        Assert.Empty(report.MissingFeatures);
    }

    /// <summary>
    /// Verifies that modern Microsoft Edge, Google Chrome (Windows/Linux), Mozilla Firefox (Linux/Windows),
    /// and iOS Safari / Chrome on iOS 17+ evaluate as <see cref="BrowserSupportStatus.Supported"/>.
    /// </summary>
    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0", "Microsoft Edge", 131)]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36", "Google Chrome", 130)]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:128.0) Gecko/20100101 Firefox/128.0", "Mozilla Firefox", 128)]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1", "iOS Safari (WebKit)", 17)]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/124.0.6367.88 Mobile/15E148 Safari/604.1", "iOS Safari (WebKit)", 17)]
    public void Evaluate_ModernSupportedBrowsers_ReturnSupported(string userAgent, string expectedName, int expectedMajor)
    {
        var report = BrowserCompatibilityEvaluator.Evaluate(new BrowserProbeSnapshot(
            IsWebHost: true,
            UserAgent: userAgent,
            SupportsWebAssembly: true,
            SupportsWasmSimd: true,
            SupportsCanvas2D: true,
            SupportsIndexedDb: true,
            SupportsWebGpu: false,
            SupportsDirectoryPicker: false));

        Assert.Equal(BrowserSupportStatus.Supported, report.Status);
        Assert.Equal(expectedName, report.BrowserName);
        Assert.Equal(expectedMajor, report.MajorVersion);
        Assert.True(report.IsSupportedBrowserFamily);
        Assert.Empty(report.MissingFeatures);
    }

    /// <summary>
    /// Verifies that older Edge, Chrome, Firefox, and iOS 16.2 versions trigger <see cref="BrowserSupportStatus.OutdatedBrowser"/>.
    /// </summary>
    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/108.0.0.0 Safari/537.36 Edg/108.0.0.0", "Microsoft Edge", 108, 113)]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 Chrome/104.0.0.0 Safari/537.36", "Google Chrome", 104, 113)]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:102.0) Gecko/20100101 Firefox/102.0", "Mozilla Firefox", 102, 115)]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 16_2 like Mac OS X) AppleWebKit/605.1.15 Version/16.2 Mobile/15E148 Safari/604.1", "iOS Safari (WebKit)", 16, 16)]
    public void Evaluate_OutdatedSupportedBrowsers_ReturnOutdatedBrowser(
        string userAgent,
        string expectedName,
        int expectedMajor,
        int expectedMin)
    {
        var report = BrowserCompatibilityEvaluator.Evaluate(new BrowserProbeSnapshot(
            IsWebHost: true,
            UserAgent: userAgent,
            SupportsWebAssembly: true,
            SupportsWasmSimd: true,
            SupportsCanvas2D: true,
            SupportsIndexedDb: true,
            SupportsWebGpu: false,
            SupportsDirectoryPicker: false));

        Assert.Equal(BrowserSupportStatus.OutdatedBrowser, report.Status);
        Assert.Equal(expectedName, report.BrowserName);
        Assert.Equal(expectedMajor, report.MajorVersion);
        Assert.Equal(expectedMin, report.MinimumVersion);
    }

    /// <summary>
    /// Verifies that an unrecognized browser family with working WASM SIMD produces a non-blocking
    /// <see cref="BrowserSupportStatus.UnsupportedBrowser"/> advisory.
    /// </summary>
    [Fact]
    public void Evaluate_UnrecognizedBrowserWithWasmSimd_ReturnsUnsupportedBrowserAdvisory()
    {
        var report = BrowserCompatibilityEvaluator.Evaluate(new BrowserProbeSnapshot(
            IsWebHost: true,
            UserAgent: "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/125.0.0.0 Safari/537.36 OPR/111.0.0.0",
            SupportsWebAssembly: true,
            SupportsWasmSimd: true,
            SupportsCanvas2D: true,
            SupportsIndexedDb: true,
            SupportsWebGpu: false,
            SupportsDirectoryPicker: false));

        Assert.Equal(BrowserSupportStatus.UnsupportedBrowser, report.Status);
        Assert.Equal("Opera", report.BrowserName);
        Assert.False(report.IsSupportedBrowserFamily);
    }

    /// <summary>
    /// Verifies that missing WebAssembly SIMD or Canvas 2D takes precedence over User-Agent and
    /// reports <see cref="BrowserSupportStatus.MissingCriticalFeatures"/> with exact feature names.
    /// </summary>
    [Fact]
    public void Evaluate_MissingWasmSimdOrCanvas_ReturnsMissingCriticalFeatures()
    {
        var report = BrowserCompatibilityEvaluator.Evaluate(new BrowserProbeSnapshot(
            IsWebHost: true,
            UserAgent: "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36",
            SupportsWebAssembly: true,
            SupportsWasmSimd: false,
            SupportsCanvas2D: false,
            SupportsIndexedDb: true,
            SupportsWebGpu: false,
            SupportsDirectoryPicker: false));

        Assert.Equal(BrowserSupportStatus.MissingCriticalFeatures, report.Status);
        Assert.Contains("WebAssembly SIMD", report.MissingFeatures);
        Assert.Contains("Canvas 2D", report.MissingFeatures);
    }
}
