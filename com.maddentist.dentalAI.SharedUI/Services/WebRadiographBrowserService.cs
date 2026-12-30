using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed class WebRadiographBrowserService(IJSRuntime js) : IRadiographBrowserService
{
    public bool CanChangeRootFolder => true;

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

    public Task<IReadOnlyList<BrowserBreadcrumb>> GetQuickLocationsAsync() =>
        Task.FromResult<IReadOnlyList<BrowserBreadcrumb>>([]);

    public async Task<BrowserLocation?> OpenInitialAsync()
    {
        try
        {
            return await js.InvokeAsync<BrowserLocation?>("fileBrowserInterop.tryRestoreRoot");
        }
        catch (JSException)
        {
            return null;
        }
    }

    public async Task<BrowserLocation?> ChooseRootFolderAsync()
    {
        try
        {
            return await js.InvokeAsync<BrowserLocation?>("fileBrowserInterop.chooseRootFolder");
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException($"Could not open folder: {ex.Message}", ex);
        }
    }

    public async Task<BrowserLocation> NavigateAsync(string path)
    {
        try
        {
            return await js.InvokeAsync<BrowserLocation>("fileBrowserInterop.navigate", path);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException($"Could not read folder: {ex.Message}", ex);
        }
    }

    public async Task<string?> GetThumbnailDataUrlAsync(string path)
    {
        try
        {
            return await js.InvokeAsync<string?>("fileBrowserInterop.getThumbnailDataUrl", path);
        }
        catch (JSException)
        {
            return null;
        }
    }

    public async Task<PickedRadiograph?> ReadImageAsync(string path)
    {
        try
        {
            return await js.InvokeAsync<PickedRadiograph?>("fileBrowserInterop.readImage", path);
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException($"Could not read image: {ex.Message}", ex);
        }
    }
}
