namespace com.maddentist.dentalAI.SharedUI.Models;

/// <summary>
/// Represents a navigable breadcrumb segment or quick-access shortcut (e.g., Pictures, C:\)
/// in the Material 3 radiograph file browser dialog.
/// </summary>
/// <param name="Label">Human-readable folder name displayed on the chip or breadcrumb button.</param>
/// <param name="Path">Host-specific folder identifier (absolute Windows path on WinUI, root-relative slash path on Web).</param>
public sealed record BrowserBreadcrumb(string Label, string Path);

/// <summary>
/// Represents a single folder or image file entry listed inside the radiograph browser dialog.
/// </summary>
/// <param name="Name">File or folder display name (without parent path).</param>
/// <param name="Path">Host-specific full or relative path passed back to <c>NavigateAsync</c> or <c>ReadImageAsync</c>.</param>
/// <param name="IsDirectory">True for navigable subdirectories; false for radiograph image files.</param>
/// <param name="SizeBytes">File size in bytes for image entries; null for folders.</param>
/// <param name="LastModified">Optional last-modified timestamp in UTC.</param>
public sealed record BrowserEntry(
    string Name,
    string Path,
    bool IsDirectory,
    long? SizeBytes = null,
    DateTimeOffset? LastModified = null
);

/// <summary>
/// Snapshot of the currently opened directory inside the radiograph browser dialog.
/// </summary>
/// <param name="DisplayName">Short name of the current folder.</param>
/// <param name="Path">Full or relative path of the current folder.</param>
/// <param name="Breadcrumbs">Ordered path segments from root to the current folder.</param>
/// <param name="Entries">Sorted list of subfolders (first) and supported image files (second).</param>
/// <param name="CanGoUp">True when a parent directory is accessible above the current folder.</param>
/// <param name="ParentPath">Path of the parent directory when <paramref name="CanGoUp"/> is true; otherwise null.</param>
public sealed record BrowserLocation(
    string DisplayName,
    string Path,
    IReadOnlyList<BrowserBreadcrumb> Breadcrumbs,
    IReadOnlyList<BrowserEntry> Entries,
    bool CanGoUp,
    string? ParentPath
);
