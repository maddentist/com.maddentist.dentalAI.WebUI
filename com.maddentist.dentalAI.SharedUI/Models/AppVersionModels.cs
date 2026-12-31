namespace com.maddentist.dentalAI.SharedUI.Models;

/// <summary>
/// Semantic category assigned to a changelog entry inside the What's New dialog.
/// </summary>
public enum ChangelogCategory
{
    /// <summary>AI model weights, segmentation/classification pipelines, or evaluation metrics updates (<c>xx</c>).</summary>
    Ai,

    /// <summary>User-facing UI features, dialogs, workflows, localization, or host enhancements (<c>yy</c>).</summary>
    Ui,

    /// <summary>Generic consolidated bug fixes, packaging, documentation, or code quality improvements.</summary>
    Maintenance
}

/// <summary>
/// Immutable structured representation of DentalAI's <c>xx.yy.zzzz</c> build version.
/// </summary>
/// <param name="AiVersion">Major version segment (<c>xx</c>) tracking AI model updates (synced from Kaggle <c>models_metadata.json</c>).</param>
/// <param name="UiVersion">Minor version segment (<c>yy</c>) tracking new UI features.</param>
/// <param name="BuildNumber">Build counter segment (<c>zzzz</c>) incremented automatically on each build.</param>
/// <param name="BuiltAtUtc">UTC timestamp when this build was generated.</param>
/// <param name="GitCommitShort">Short Git commit hash of the workspace at build time (empty if built outside Git).</param>
public sealed record AppVersionInfo(
    int AiVersion,
    int UiVersion,
    int BuildNumber,
    string BuiltAtUtc,
    string GitCommitShort)
{
    /// <summary>
    /// Full zero-padded version string in <c>xx.yy.zzzz</c> format (e.g., <c>"13.06.0041"</c>).
    /// </summary>
    public string FullVersion => FormatFullVersion(AiVersion, UiVersion, BuildNumber);

    /// <summary>
    /// Feature-level version key in <c>xx.yy</c> format (e.g., <c>"13.06"</c>).
    /// Used by the What's New dialog to trigger only when <c>xx</c> or <c>yy</c> changes.
    /// </summary>
    public string FeatureVersion => FormatFeatureVersion(AiVersion, UiVersion);

    /// <summary>
    /// Formats numeric components into the canonical <c>xx.yy.zzzz</c> string.
    /// </summary>
    /// <param name="aiVersion">AI model version (<c>xx</c>).</param>
    /// <param name="uiVersion">UI feature version (<c>yy</c>).</param>
    /// <param name="buildNumber">Build number (<c>zzzz</c>).</param>
    /// <returns>Zero-padded <c>xx.yy.zzzz</c> version string.</returns>
    public static string FormatFullVersion(int aiVersion, int uiVersion, int buildNumber) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{Math.Max(0, aiVersion):D2}.{Math.Max(0, uiVersion):D2}.{Math.Max(0, buildNumber):D4}");

    /// <summary>
    /// Formats the AI and UI version segments into the canonical <c>xx.yy</c> feature key.
    /// </summary>
    /// <param name="aiVersion">AI model version (<c>xx</c>).</param>
    /// <param name="uiVersion">UI feature version (<c>yy</c>).</param>
    /// <returns>Zero-padded <c>xx.yy</c> feature version key.</returns>
    public static string FormatFeatureVersion(int aiVersion, int uiVersion) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{Math.Max(0, aiVersion):D2}.{Math.Max(0, uiVersion):D2}");
}

/// <summary>
/// Single categorized, bilingual change item displayed inside DentalAI's What's New changelog dialog.
/// </summary>
/// <param name="Category">Whether this item pertains to AI models, UI features, or maintenance.</param>
/// <param name="TitleEn">Short English heading for the change (empty for single-sentence entries).</param>
/// <param name="TitleFr">Short French heading for the change (empty for single-sentence entries).</param>
/// <param name="SummaryEn">Explanatory English description of the change.</param>
/// <param name="SummaryFr">Explanatory French description of the change.</param>
/// <param name="Date">Short ISO date (<c>yyyy-MM-dd</c>) when the change was recorded.</param>
public sealed record ChangelogItem(
    ChangelogCategory Category,
    string TitleEn,
    string TitleFr,
    string SummaryEn,
    string SummaryFr,
    string Date)
{
    /// <summary>
    /// Returns the localized title matching <paramref name="languageCode"/>, falling back to English.
    /// </summary>
    /// <param name="languageCode">Active two-letter language code (e.g., <c>"en"</c>, <c>"fr"</c>).</param>
    /// <returns>Localized title string, or empty if the item has no title.</returns>
    public string GetTitle(string? languageCode) =>
        string.Equals(languageCode, "fr", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(TitleFr)
            ? TitleFr
            : TitleEn;

    /// <summary>
    /// Returns the localized explanatory description matching <paramref name="languageCode"/>, falling back to English.
    /// </summary>
    /// <param name="languageCode">Active two-letter language code (e.g., <c>"en"</c>, <c>"fr"</c>).</param>
    /// <returns>Localized explanatory description string.</returns>
    public string GetSummary(string? languageCode) =>
        string.Equals(languageCode, "fr", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(SummaryFr)
            ? SummaryFr
            : SummaryEn;
}

/// <summary>
/// Grouped set of changelog entries belonging to a release milestone (such as the current <c>xx.yy</c> release
/// or earlier milestones).
/// </summary>
/// <param name="VersionLabel">Display version label (e.g., <c>"13.06"</c> or <c>"History"</c>).</param>
/// <param name="ReleaseDate">Most recent ISO date (<c>yyyy-MM-dd</c>) among items in this group.</param>
/// <param name="IsCurrentRelease"><c>true</c> for the currently running <c>xx.yy</c> release group.</param>
/// <param name="Items">Ordered list of categorized changelog items in this group.</param>
public sealed record ChangelogRelease(
    string VersionLabel,
    string ReleaseDate,
    bool IsCurrentRelease,
    IReadOnlyList<ChangelogItem> Items);
