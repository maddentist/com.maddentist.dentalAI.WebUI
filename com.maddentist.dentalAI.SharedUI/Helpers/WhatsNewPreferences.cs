using System.Globalization;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Describes which semantic segment(s) of <c>xx.yy.zzzz</c> changed compared to the last version
/// acknowledged by the user.
/// </summary>
public enum VersionChangeKind
{
    /// <summary>Neither <c>xx</c> (AI model) nor <c>yy</c> (UI features) changed; only build <c>zzzz</c> may have incremented.</summary>
    Unchanged,

    /// <summary>No previous version was stored yet (first launch with What's New tracking).</summary>
    Initial,

    /// <summary>Only the AI model version (<c>xx</c>) changed.</summary>
    AiModelUpdated,

    /// <summary>Only the UI feature version (<c>yy</c>) changed.</summary>
    UiFeaturesUpdated,

    /// <summary>Both the AI model version (<c>xx</c>) and UI feature version (<c>yy</c>) changed.</summary>
    AiAndUiUpdated
}

/// <summary>
/// Pure helper governing automatic display of DentalAI's What's New dialog.
/// Persists only the <c>xx.yy</c> feature key in <see cref="IAppSettingsService"/> so the dialog
/// appears exclusively when <c>xx</c> (AI model version) or <c>yy</c> (UI feature version) changes
/// and never re-prompts for plain build-number (<c>zzzz</c>) increments.
/// </summary>
public static class WhatsNewPreferences
{
    /// <summary>
    /// Settings key storing the last seen <c>xx.yy</c> feature version in <see cref="IAppSettingsService"/>.
    /// </summary>
    public const string SettingKey = "dentalai-last-seen-feature-version";

    /// <summary>
    /// Checks whether the What's New dialog should open automatically on launch for <paramref name="currentVersion"/>.
    /// </summary>
    /// <param name="settings">Application settings store to read the last seen <c>xx.yy</c> value from.</param>
    /// <param name="currentVersion">Current build's structured <c>xx.yy.zzzz</c> version metadata.</param>
    /// <returns>
    /// A tuple indicating whether the dialog should open and which version segment(s) changed.
    /// </returns>
    public static async Task<(bool ShouldShow, VersionChangeKind ChangeKind)> EvaluateLaunchAsync(
        IAppSettingsService settings,
        AppVersionInfo currentVersion)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(currentVersion);

        var lastSeen = await settings.GetAsync(SettingKey);
        var kind = ClassifyChange(lastSeen, currentVersion);
        return (kind != VersionChangeKind.Unchanged, kind);
    }

    /// <summary>
    /// Persists <paramref name="currentVersion"/>'s <c>xx.yy</c> feature key so future builds with the
    /// same <c>xx</c> and <c>yy</c> (differing only in <c>zzzz</c>) do not re-open What's New.
    /// </summary>
    /// <param name="settings">Application settings store to write to.</param>
    /// <param name="currentVersion">Current build's version metadata.</param>
    public static Task MarkSeenAsync(IAppSettingsService settings, AppVersionInfo currentVersion)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(currentVersion);

        return settings.SetAsync(SettingKey, currentVersion.FeatureVersion);
    }

    /// <summary>
    /// Compares a previously stored <c>xx.yy</c> string against <paramref name="currentVersion"/>
    /// to determine whether <c>xx</c> (AI), <c>yy</c> (UI), both, or neither changed.
    /// </summary>
    /// <param name="lastSeenFeatureVersion">Stored <c>xx.yy</c> value from settings, or <c>null</c> on first launch.</param>
    /// <param name="currentVersion">Current build's version metadata.</param>
    /// <returns>The classified <see cref="VersionChangeKind"/>.</returns>
    public static VersionChangeKind ClassifyChange(string? lastSeenFeatureVersion, AppVersionInfo currentVersion)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);

        if (string.IsNullOrWhiteSpace(lastSeenFeatureVersion))
        {
            return VersionChangeKind.Initial;
        }

        if (!TryParseFeatureVersion(lastSeenFeatureVersion, out var prevAi, out var prevUi))
        {
            // Fallback string comparison if a legacy or unexpected format was stored.
            return string.Equals(lastSeenFeatureVersion.Trim(), currentVersion.FeatureVersion, StringComparison.OrdinalIgnoreCase)
                ? VersionChangeKind.Unchanged
                : VersionChangeKind.AiAndUiUpdated;
        }

        var aiChanged = prevAi != currentVersion.AiVersion;
        var uiChanged = prevUi != currentVersion.UiVersion;

        return (aiChanged, uiChanged) switch
        {
            (false, false) => VersionChangeKind.Unchanged,
            (true, false) => VersionChangeKind.AiModelUpdated,
            (false, true) => VersionChangeKind.UiFeaturesUpdated,
            (true, true) => VersionChangeKind.AiAndUiUpdated
        };
    }

    /// <summary>
    /// Parses a stored <c>xx.yy</c> (or <c>xx.yy.zzzz</c>) string into its numeric <c>xx</c> and <c>yy</c> components.
    /// </summary>
    /// <param name="raw">Raw version string to parse.</param>
    /// <param name="aiVersion">Parsed <c>xx</c> AI model version.</param>
    /// <param name="uiVersion">Parsed <c>yy</c> UI feature version.</param>
    /// <returns><c>true</c> if at least two non-negative integer segments were parsed; otherwise <c>false</c>.</returns>
    public static bool TryParseFeatureVersion(string? raw, out int aiVersion, out int uiVersion)
    {
        aiVersion = 0;
        uiVersion = 0;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var parts = trimmed.Split('.', StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out aiVersion)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out uiVersion);
    }
}
