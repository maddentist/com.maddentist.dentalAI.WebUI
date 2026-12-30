using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Blazor WebAssembly implementation of <see cref="IRadiographBrowserService"/> backed by the
/// browser's File System Access API (<c>window.showDirectoryPicker</c>) and IndexedDB handle
/// persistence in <c>fileBrowserInterop.js</c>.
/// </summary>
/// <param name="js">Blazor JavaScript runtime used to call <c>window.fileBrowserInterop</c>.</param>
/// <param name="loc">Localization service used for user-facing filesystem error messages.</param>
public sealed class WebRadiographBrowserService(IJSRuntime js, ILocalizationService loc) : IRadiographBrowserService
{
    /// <inheritdoc />
    /// <remarks>Web browsers restrict directory access to an explicitly chosen root folder, so users can switch it.</remarks>
    public bool CanChangeRootFolder => true;

    /// <inheritdoc />
    public async Task<bool> IsSupportedAsync()
    {
        try
        {
            return await js.InvokeAsync<bool>("fileBrowserInterop.isSupported");
        }
        catch (JSException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    /// <remarks>Browsers cannot enumerate local OS drives or special folders, so quick locations are empty on Web.</remarks>
    public Task<IReadOnlyList<BrowserBreadcrumb>> GetQuickLocationsAsync() =>
        Task.FromResult<IReadOnlyList<BrowserBreadcrumb>>([]);

    /// <inheritdoc />
    public async Task<BrowserLocation?> OpenInitialAsync()
    {
        try
        {
            // Attempts to restore the previously authorized root directory handle and last visited subfolder.
            return await js.InvokeAsync<BrowserLocation?>("fileBrowserInterop.tryRestoreRoot");
        }
        catch (JSException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<BrowserLocation?> ChooseRootFolderAsync()
    {
        try
        {
            return await js.InvokeAsync<BrowserLocation?>("fileBrowserInterop.chooseRootFolder");
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException(loc.Format("Error_CouldNotOpenFolder", ex.Message), ex);
        }
    }

    /// <inheritdoc />
    public async Task<BrowserLocation> NavigateAsync(string path)
    {
        try
        {
            return await js.InvokeAsync<BrowserLocation>("fileBrowserInterop.navigate", path);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException(loc.Format("Error_CouldNotReadFolder", ex.Message), ex);
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetThumbnailDataUrlAsync(string path)
    {
        try
        {
            // Returns a lightweight LRU-cached object blob: URL (240px max dimension JPEG).
            return await js.InvokeAsync<string?>("fileBrowserInterop.getThumbnailDataUrl", path);
        }
        catch (JSException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<PickedRadiograph?> ReadImageAsync(string path)
    {
        try
        {
            return await js.InvokeAsync<PickedRadiograph?>("fileBrowserInterop.readImage", path);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException(loc.Format("Error_CouldNotReadImage", ex.Message), ex);
        }
    }
}
