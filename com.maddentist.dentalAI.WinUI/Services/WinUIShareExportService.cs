using System.Text;
using com.maddentist.dentalAI.SharedUI.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Native Windows WinUI 3 / .NET MAUI implementation of <see cref="IShareExportService"/>.
/// Supports clipboard copy (<see cref="Clipboard.Default"/>), native Windows Save File picker
/// (<see cref="FileSavePicker"/> initialized with the desktop window HWND), direct vector A4 PDF
/// generation via <c>CoreWebView2.PrintToPdfAsync</c>, and the native Windows Share sheet
/// (<see cref="Share.Default"/>).
/// </summary>
public sealed class WinUIShareExportService : IShareExportService
{
    /// <inheritdoc />
    public Task<ShareExportCapabilities> GetCapabilitiesAsync() =>
        Task.FromResult(new ShareExportCapabilities(
            CanCopyToClipboard: true,
            CanSaveToFile: true,
            CanNativeShare: true,
            CanSavePdf: true,
            CanSharePdf: true));

    /// <inheritdoc />
    public async Task<ShareExportResult> CopyToClipboardAsync(string content)
    {
        try
        {
            await MainThread.InvokeOnMainThreadAsync(() => Clipboard.Default.SetTextAsync(content));
            return new ShareExportResult(true);
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WinUIShareExportService), "copy_to_clipboard", ex);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<ShareExportResult> SaveToFileAsync(string content, string suggestedFileName)
    {
        try
        {
            // WinRT FileSavePicker must be initialized with the active native window HWND on the UI thread.
            var pickedFile = await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var windows = Application.Current?.Windows;
                var mauiWindow = windows is { Count: > 0 } ? windows[0] : null;
                if (mauiWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
                {
                    return null;
                }

                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName)
                };
                picker.FileTypeChoices.Add("HL7 FHIR JSON", [".json"]);

                var hwnd = WindowNative.GetWindowHandle(nativeWindow);
                InitializeWithWindow.Initialize(picker, hwnd);

                return await picker.PickSaveFileAsync();
            });

            if (pickedFile is null)
            {
                return new ShareExportResult(false, Cancelled: true);
            }

            await File.WriteAllTextAsync(pickedFile.Path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return new ShareExportResult(true, Cancelled: false, Detail: pickedFile.Path);
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIShareExportService), "save_to_file", ex);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<ShareExportResult> ShareNativelyAsync(string content, string suggestedFileName, string title)
    {
        try
        {
            // Write the FHIR payload to a clean temporary file in MAUI CacheDirectory for Windows Share attachment.
            var shareDir = Path.Combine(FileSystem.CacheDirectory, "fhir-share");
            Directory.CreateDirectory(shareDir);

            var safeName = Path.GetFileName(suggestedFileName);
            if (string.IsNullOrWhiteSpace(safeName))
            {
                safeName = "dentalai_odontogram.fhir.json";
            }

            var tempPath = Path.Combine(shareDir, safeName);
            await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            await MainThread.InvokeOnMainThreadAsync(() =>
                Share.Default.RequestAsync(new ShareFileRequest
                {
                    Title = title,
                    File = new ShareFile(tempPath, "application/fhir+json")
                }));

            return new ShareExportResult(true);
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIShareExportService), "share_natively", ex);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<ShareExportResult> SavePdfFromPrintRootAsync(string suggestedFileName)
    {
        try
        {
            // Step 1: Prompt the user for a destination .pdf path using the native Windows Save picker.
            var pickedFile = await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var windows = Application.Current?.Windows;
                var mauiWindow = windows is { Count: > 0 } ? windows[0] : null;
                if (mauiWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
                {
                    return null;
                }

                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName)
                };
                picker.FileTypeChoices.Add("PDF Document", [".pdf"]);

                var hwnd = WindowNative.GetWindowHandle(nativeWindow);
                InitializeWithWindow.Initialize(picker, hwnd);

                return await picker.PickSaveFileAsync();
            });

            if (pickedFile is null)
            {
                return new ShareExportResult(false, Cancelled: true);
            }

            // Step 2: Render the mounted @media print summary sheet directly to the selected PDF path via WebView2.
            var rendered = await RenderActiveWebViewToPdfAsync(pickedFile.Path);
            return rendered
                ? new ShareExportResult(true, Cancelled: false, Detail: pickedFile.Path)
                : new ShareExportResult(false, Cancelled: false, Detail: "WebView2 PDF rendering failed.");
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIShareExportService), "save_pdf", ex);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<ShareExportResult> SharePdfFromPrintRootAsync(string suggestedFileName, string title)
    {
        try
        {
            // Step 1: Render the mounted summary sheet to a clean temporary .pdf file in MAUI CacheDirectory.
            var shareDir = Path.Combine(FileSystem.CacheDirectory, "summary-share");
            Directory.CreateDirectory(shareDir);

            var safeName = Path.GetFileName(suggestedFileName);
            if (string.IsNullOrWhiteSpace(safeName))
            {
                safeName = "dentalai_clinical_summary.pdf";
            }

            var tempPdfPath = Path.Combine(shareDir, safeName);
            var rendered = await RenderActiveWebViewToPdfAsync(tempPdfPath);
            if (!rendered)
            {
                return new ShareExportResult(false, Cancelled: false, Detail: "WebView2 PDF rendering failed.");
            }

            // Step 2: Hand the generated PDF file to the native Windows Share sheet.
            await MainThread.InvokeOnMainThreadAsync(() =>
                Share.Default.RequestAsync(new ShareFileRequest
                {
                    Title = title,
                    File = new ShareFile(tempPdfPath, "application/pdf")
                }));

            return new ShareExportResult(true);
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIShareExportService), "share_pdf", ex);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<ShareExportResult> SavePngBytesAsync(byte[] pngBytes, string suggestedFileName)
    {
        try
        {
            var pickedFile = await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var windows = Application.Current?.Windows;
                var mauiWindow = windows is { Count: > 0 } ? windows[0] : null;
                if (mauiWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
                {
                    return null;
                }

                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                    SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName)
                };
                picker.FileTypeChoices.Add("PNG Image", [".png"]);

                var hwnd = WindowNative.GetWindowHandle(nativeWindow);
                InitializeWithWindow.Initialize(picker, hwnd);

                return await picker.PickSaveFileAsync();
            });

            if (pickedFile is null)
            {
                return new ShareExportResult(false, Cancelled: true);
            }

            await File.WriteAllBytesAsync(pickedFile.Path, pngBytes);
            return new ShareExportResult(true, Cancelled: false, Detail: pickedFile.Path);
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIShareExportService), "save_png", ex);
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }

    /// <summary>
    /// Invokes <c>CoreWebView2.PrintToPdfAsync</c> on the active WinUI <see cref="MainPage"/> WebView2
    /// using A4 portrait dimensions and background-color preservation so the mounted <c>#dentalai-print-root</c>
    /// sheet exports with sharp vector text and exact clinical tooth colors.
    /// </summary>
    /// <param name="outputPdfPath">Absolute destination path for the generated <c>.pdf</c> file.</param>
    /// <returns><c>true</c> if WebView2 wrote the PDF successfully.</returns>
    private static Task<bool> RenderActiveWebViewToPdfAsync(string outputPdfPath) =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var windows = Application.Current?.Windows;
            var mainPage = windows is { Count: > 0 } ? windows[0].Page as MainPage : null;
            var coreWebView2 = mainPage?.NativeWebView?.CoreWebView2;
            if (coreWebView2 is null)
            {
                return false;
            }

            var settings = coreWebView2.Environment.CreatePrintSettings();
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            // Standard ISO A4 portrait dimensions (210 mm × 297 mm = 8.27 in × 11.69 in).
            // Zero PDF page margins match @page { margin: 0 } while .cs-page supplies clean 10 mm inner padding.
            settings.PageWidth = 8.27;
            settings.PageHeight = 11.69;
            settings.MarginTop = 0;
            settings.MarginBottom = 0;
            settings.MarginLeft = 0;
            settings.MarginRight = 0;

            return await coreWebView2.PrintToPdfAsync(outputPdfPath, settings);
        });
}
