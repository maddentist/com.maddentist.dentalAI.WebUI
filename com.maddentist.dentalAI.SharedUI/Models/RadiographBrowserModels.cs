namespace com.maddentist.dentalAI.SharedUI.Models;

public sealed record BrowserBreadcrumb(string Label, string Path);

public sealed record BrowserEntry(
    string Name,
    string Path,
    bool IsDirectory,
    long? SizeBytes = null,
    DateTimeOffset? LastModified = null
);

public sealed record BrowserLocation(
    string DisplayName,
    string Path,
    IReadOnlyList<BrowserBreadcrumb> Breadcrumbs,
    IReadOnlyList<BrowserEntry> Entries,
    bool CanGoUp,
    string? ParentPath
);
