using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.WebUI;

/// <summary>
/// Blazor WebAssembly implementation of <see cref="IShareExportService"/>.
/// Exposes clipboard copy everywhere and browser Web Share API (<c>navigator.share</c>) when supported,
/// while intentionally disabling local file saving (reserved for the WinUI desktop host).
/// </summary>
public sealed class WebShareExportService(IJSRuntime js) : IShareExportService
{
    /// <summary>JS interop bridge to <c>appInterop.js</c>.</summary>
    private readonly IJSRuntime _js = js;

    /// <summary>DTO matching the return shape of <c>appInterop.shareNative</c>.</summary>
    private sealed record JsShareOutcome(bool Succeeded, bool Cancelled, string? Detail);

    /// <inheritdoc />
    public async Task<ShareExportCapabilities> GetCapabilitiesAsync()
    {
        var canNativeShare = false;
        try
        {
            canNativeShare = await _js.InvokeAsync<bool>("appInterop.canNativeShare");
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WebShareExportService), "can_native_share", ex);
            canNativeShare = false;
        }

        // File saving and direct PDF generation are reserved for the WinUI desktop host
        // (WebAssembly users print or save as PDF directly via the browser Print dialog).
        return new ShareExportCapabilities(
            CanCopyToClipboard: true,
            CanSaveToFile: false,
            CanNativeShare: canNativeShare,
            CanSavePdf: false,
            CanSharePdf: false);
    }

    /// <inheritdoc />
    public async Task<ShareExportResult> CopyToClipboardAsync(string content)
    {
        try
        {
            var ok = await _js.InvokeAsync<bool>("appInterop.copyTextToClipboard", content);
            return new ShareExportResult(ok, Cancelled: false, Detail: ok ? null : "Clipboard write rejected by browser.");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WebShareExportService), "copy_to_clipboard", ex);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

    /// <inheritdoc />
    public Task<ShareExportResult> SaveToFileAsync(string content, string suggestedFileName) =>
        Task.FromResult(new ShareExportResult(false, Cancelled: false, Detail: "File saving is available only in the WinUI desktop app."));

    /// <inheritdoc />
    public async Task<ShareExportResult> ShareNativelyAsync(string content, string suggestedFileName, string title)
    {
        try
        {
            var outcome = await _js.InvokeAsync<JsShareOutcome>(
                "appInterop.shareNative",
                content,
                suggestedFileName,
                title);

            return new ShareExportResult(outcome.Succeeded, outcome.Cancelled, outcome.Detail);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WebShareExportService), "share_natively", ex);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

    /// <inheritdoc />
    public Task<ShareExportResult> SavePdfFromPrintRootAsync(string suggestedFileName) =>
        Task.FromResult(new ShareExportResult(false, Cancelled: false, Detail: "Direct PDF file saving is available only in the WinUI desktop app. Use Print / Save as PDF instead."));

    /// <inheritdoc />
    public Task<ShareExportResult> SharePdfFromPrintRootAsync(string suggestedFileName, string title) =>
        Task.FromResult(new ShareExportResult(false, Cancelled: false, Detail: "Direct PDF sharing is available only in the WinUI desktop app."));

    /// <inheritdoc />
    public Task<ShareExportResult> SavePngBytesAsync(byte[] pngBytes, string suggestedFileName) =>
        Task.FromResult(new ShareExportResult(false, Cancelled: false, Detail: "Use browser download via phiDeidInterop.exportCleanPng on WebAssembly."));
}
