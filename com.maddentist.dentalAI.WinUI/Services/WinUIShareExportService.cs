using System.Text;
using com.maddentist.dentalAI.SharedUI.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Native Windows WinUI 3 / .NET MAUI implementation of <see cref="IShareExportService"/>.
/// Supports clipboard copy (<see cref="Clipboard.Default"/>), native Windows Save File picker
/// (<see cref="FileSavePicker"/> initialized with the desktop window HWND), and the native Windows
/// Share sheet (<see cref="Share.Default"/>).
/// </summary>
public sealed class WinUIShareExportService : IShareExportService
{
    /// <inheritdoc />
    public Task<ShareExportCapabilities> GetCapabilitiesAsync() =>
        Task.FromResult(new ShareExportCapabilities(
            CanCopyToClipboard: true,
            CanSaveToFile: true,
            CanNativeShare: true));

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
            return new ShareExportResult(false, Cancelled: false, Detail: ex.Message);
        }
    }
}
