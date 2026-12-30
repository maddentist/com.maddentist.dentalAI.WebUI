using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

public interface IRadiographBrowserService
{
    bool CanChangeRootFolder { get; }

    Task<bool> IsSupportedAsync();

    Task<IReadOnlyList<BrowserBreadcrumb>> GetQuickLocationsAsync();

    Task<BrowserLocation?> OpenInitialAsync();

    Task<BrowserLocation?> ChooseRootFolderAsync();

    Task<BrowserLocation> NavigateAsync(string path);

    Task<string?> GetThumbnailDataUrlAsync(string path);

    Task<PickedRadiograph?> ReadImageAsync(string path);
}
