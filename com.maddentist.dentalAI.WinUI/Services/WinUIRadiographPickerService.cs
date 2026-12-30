using com.maddentist.dentalAI.SharedUI.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Opens the native WinUI 3 FileOpenPicker parented to the WinUI 3 window's HWND.
/// Avoids the WebView2 HTML file-input modal deadlock (especially in FullScreen mode).
/// </summary>
public sealed class WinUIRadiographPickerService : IRadiographPickerService
{
    public bool UsesNativePicker => true;

    public async Task<PickedRadiograph?> PickRadiographAsync()
    {
        var pickedFile = await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var mauiWindow = Application.Current?.Windows.FirstOrDefault();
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

    private static string GuessContentType(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff",
        _ => "image/png"
    };
}
