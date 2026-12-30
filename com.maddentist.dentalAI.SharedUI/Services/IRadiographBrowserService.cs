using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Abstracts folder navigation and lazy thumbnail generation for the custom in-app Material 3
/// radiograph browser dialog (which avoids OS modal file dialogs that exit fullscreen on Web).
/// Backed by the File System Access API + IndexedDB on WebAssembly and <c>System.IO</c> + Shell thumbnails on WinUI.
/// </summary>
public interface IRadiographBrowserService
{
    /// <summary>
    /// True on hosts (WebAssembly) where browsing is scoped to a user-authorized root folder handle
    /// that the user can switch via a "Change folder" action.
    /// </summary>
    bool CanChangeRootFolder { get; }

    /// <summary>
    /// Checks whether directory browsing is supported on the current host/browser.
    /// </summary>
    Task<bool> IsSupportedAsync();

    /// <summary>
    /// Returns host-specific quick-access shortcuts (e.g., Pictures, Downloads, local drives on WinUI; empty on Web).
    /// </summary>
    Task<IReadOnlyList<BrowserBreadcrumb>> GetQuickLocationsAsync();

    /// <summary>
    /// Opens the remembered last directory (or default starting location) when the browser dialog opens.
    /// Returns <c>null</c> on Web when no folder handle has been authorized yet.
    /// </summary>
    Task<BrowserLocation?> OpenInitialAsync();

    /// <summary>
    /// Prompts the user to pick a new root folder (Web File System Access API) or opens the initial folder (WinUI).
    /// </summary>
    Task<BrowserLocation?> ChooseRootFolderAsync();

    /// <summary>
    /// Lists subdirectories and supported radiograph image files inside the specified folder path.
    /// </summary>
    /// <param name="path">Target folder path (absolute OS path on WinUI, root-relative slash path on Web).</param>
    Task<BrowserLocation> NavigateAsync(string path);

    /// <summary>
    /// Generates or retrieves a compact preview URL (<c>blob:</c> URL on Web, <c>data:</c> URL on WinUI)
    /// for a single radiograph file entry. Called lazily only for thumbnails visible in the viewport.
    /// </summary>
    /// <param name="path">Host-specific image file path.</param>
    Task<string?> GetThumbnailDataUrlAsync(string path);

    /// <summary>
    /// Reads the full raw bytes of the selected radiograph image for canvas rendering and inference.
    /// </summary>
    /// <param name="path">Host-specific image file path.</param>
    Task<PickedRadiograph?> ReadImageAsync(string path);
}
