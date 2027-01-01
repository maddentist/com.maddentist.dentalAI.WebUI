using System.Runtime.InteropServices.WindowsRuntime;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Native local filesystem radiograph browser for WinUI 3 using <c>System.IO</c> directory enumeration,
/// Windows' hardware-cached Shell thumbnails (<see cref="StorageFile.GetThumbnailAsync"/>), and
/// <see cref="Preferences.Default"/> persistence for remembering the last visited folder.
/// </summary>
/// <param name="loc">Localization service used to translate special folder labels (Pictures, Downloads, etc.).</param>
public sealed class WinUIRadiographBrowserService(ILocalizationService loc) : IRadiographBrowserService
{
    /// <summary>Supported panoramic radiograph image extensions (case-insensitive).</summary>
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff"
    };

    /// <summary>Preference key in <see cref="Preferences.Default"/> storing the last browsed Windows directory.</summary>
    private const string LastFolderPreferenceKey = "LastBrowserFolder";

    /// <summary>In-memory cache of the most recently navigated folder path for instant re-opening.</summary>
    private string? _lastPath;

    /// <inheritdoc />
    /// <remarks>WinUI has unrestricted access to local drives via quick locations and breadcrumbs, so no root-folder picker is needed.</remarks>
    public bool CanChangeRootFolder => false;

    /// <inheritdoc />
    public Task<bool> IsSupportedAsync() => Task.FromResult(true);

    /// <inheritdoc />
    public Task<IReadOnlyList<BrowserBreadcrumb>> GetQuickLocationsAsync()
    {
        var locations = new List<BrowserBreadcrumb>();

        void TryAddSpecial(string label, string? folder)
        {
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                locations.Add(new BrowserBreadcrumb(label, folder));
            }
        }

        // Step 1: Add localized common user folders when they exist on the machine.
        TryAddSpecial(loc["BrowserQuick_Pictures"], Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            TryAddSpecial(loc["BrowserQuick_Downloads"], Path.Combine(userProfile, "Downloads"));
        }
        TryAddSpecial(loc["BrowserQuick_Desktop"], Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        TryAddSpecial(loc["BrowserQuick_Documents"], Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

        // Step 2: Append all ready local/external Windows drives (e.g., "OS (C:)", "Data (D:)").
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
        {
            var root = drive.RootDirectory.FullName;
            var label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                ? root.TrimEnd('\\')
                : $"{drive.VolumeLabel} ({root.TrimEnd('\\')})";
            locations.Add(new BrowserBreadcrumb(label, root));
        }

        return Task.FromResult<IReadOnlyList<BrowserBreadcrumb>>(locations);
    }

    /// <inheritdoc />
    public async Task<BrowserLocation?> OpenInitialAsync()
    {
        // Prefer the last visited folder (memory or persisted Preferences), falling back to Pictures / UserProfile.
        var savedPath = _lastPath ?? Preferences.Default.Get(LastFolderPreferenceKey, string.Empty);
        if (!string.IsNullOrWhiteSpace(savedPath) && Directory.Exists(savedPath))
        {
            return await NavigateAsync(savedPath);
        }

        var quick = await GetQuickLocationsAsync();
        var startPath = quick.Count > 0
            ? quick[0].Path
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return await NavigateAsync(startPath);
    }

    /// <inheritdoc />
    public Task<BrowserLocation?> ChooseRootFolderAsync() => OpenInitialAsync();

    /// <inheritdoc />
    public Task<BrowserLocation> NavigateAsync(string path)
    {
        // Run filesystem enumeration on a background thread so large folders never stutter WebView2.
        return Task.Run(() =>
        {
            var dirInfo = new DirectoryInfo(path);
            if (!dirInfo.Exists)
            {
                throw new DirectoryNotFoundException(loc.Format("Error_FolderNotFound", path));
            }

            // Persist the new location so reopening the browser resumes right here.
            _lastPath = dirInfo.FullName;
            Preferences.Default.Set(LastFolderPreferenceKey, _lastPath);
            var entries = new List<BrowserEntry>();

            var enumOpts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = System.IO.FileAttributes.System | System.IO.FileAttributes.Hidden
            };

            foreach (var sub in dirInfo.EnumerateDirectories("*", enumOpts))
            {
                entries.Add(new BrowserEntry(
                    Name: sub.Name,
                    Path: sub.FullName,
                    IsDirectory: true,
                    LastModified: sub.LastWriteTimeUtc
                ));
            }

            foreach (var file in dirInfo.EnumerateFiles("*", enumOpts))
            {
                if (!ImageExtensions.Contains(file.Extension)) continue;
                entries.Add(new BrowserEntry(
                    Name: file.Name,
                    Path: file.FullName,
                    IsDirectory: false,
                    SizeBytes: file.Length,
                    LastModified: file.LastWriteTimeUtc
                ));
            }

            // Sort folders before files, then alphabetically (case-insensitive).
            entries.Sort((a, b) =>
            {
                if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            var breadcrumbs = BuildBreadcrumbs(dirInfo);
            var parentPath = dirInfo.Parent?.FullName;

            return new BrowserLocation(
                DisplayName: string.IsNullOrWhiteSpace(dirInfo.Name) ? dirInfo.FullName : dirInfo.Name,
                Path: dirInfo.FullName,
                Breadcrumbs: breadcrumbs,
                Entries: entries,
                CanGoUp: parentPath is not null,
                ParentPath: parentPath
            );
        });
    }

    /// <inheritdoc />
    public async Task<string?> GetThumbnailDataUrlAsync(string path)
    {
        try
        {
            // Leverage the Windows Shell thumbnail cache (240px) rather than decoding full 40-60 MB PNGs.
            var storageFile = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await storageFile.GetThumbnailAsync(
                ThumbnailMode.PicturesView,
                240,
                ThumbnailOptions.ResizeThumbnail);

            if (thumb is null || thumb.Size == 0)
            {
                return null;
            }

            var bytes = new byte[thumb.Size];
            await thumb.ReadAsync(bytes.AsBuffer(), (uint)thumb.Size, Windows.Storage.Streams.InputStreamOptions.None);
            var mime = string.IsNullOrWhiteSpace(thumb.ContentType) ? "image/jpeg" : thumb.ContentType;
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WinUIRadiographBrowserService), "get_thumbnail", ex);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<PickedRadiograph?> ReadImageAsync(string path)
    {
        if (!File.Exists(path)) return null;

        var bytes = await File.ReadAllBytesAsync(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var mime = ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".tif" or ".tiff" => "image/tiff",
            _ => "image/png"
        };

        return new PickedRadiograph(Path.GetFileName(path), mime, bytes, path);
    }

    /// <summary>Walks up the parent chain of <paramref name="dir"/> to build root-to-leaf breadcrumb segments.</summary>
    private static List<BrowserBreadcrumb> BuildBreadcrumbs(DirectoryInfo dir)
    {
        var stack = new Stack<BrowserBreadcrumb>();
        var current = dir;
        while (current is not null)
        {
            var label = current.Parent is null
                ? current.FullName.TrimEnd('\\')
                : current.Name;
            stack.Push(new BrowserBreadcrumb(label, current.FullName));
            current = current.Parent;
        }
        return [.. stack];
    }
}
