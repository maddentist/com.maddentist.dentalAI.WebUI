using com.maddentist.dentalAI.SharedUI.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Opens the native WinUI 3 <see cref="FileOpenPicker"/> parented to the desktop window's HWND.
/// Avoids a WebView2 HTML <c>&lt;input type="file"&gt;</c> modal deadlock on Windows (especially in FullScreen mode)
/// and returns the full file path in <see cref="PickedRadiograph.SourcePath"/> for study reopening.
/// </summary>
public sealed class WinUIRadiographPickerService : IRadiographPickerService
{
    /// <inheritdoc />
    public bool UsesNativePicker => true;

    /// <inheritdoc />
    public async Task<PickedRadiograph?> PickRadiographAsync()
    {
        // WinRT FileOpenPicker must be initialized with the native window HWND on the UI thread.
        var pickedFile = await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var windows = Application.Current?.Windows;
            var mauiWindow = windows is { Count: > 0 } ? windows[0] : null;
            if (mauiWindow?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
            {
                return null;
            }

            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.Thumbnail,
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };

            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".bmp");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".tif");
            picker.FileTypeFilter.Add(".tiff");

            var hwnd = WindowNative.GetWindowHandle(nativeWindow);
            InitializeWithWindow.Initialize(picker, hwnd);

            return await picker.PickSingleFileAsync();
        });

        if (pickedFile is null) return null;

        var bytes = await File.ReadAllBytesAsync(pickedFile.Path);
        var contentType = string.IsNullOrWhiteSpace(pickedFile.ContentType)
            ? GuessContentType(pickedFile.FileType)
            : pickedFile.ContentType;

        return new PickedRadiograph(pickedFile.Name, contentType, bytes, pickedFile.Path);
    }

    /// <summary>Infers an HTTP MIME type from a file extension when WinRT does not populate ContentType.</summary>
    private static string GuessContentType(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff",
        _ => "image/png"
    };
}
