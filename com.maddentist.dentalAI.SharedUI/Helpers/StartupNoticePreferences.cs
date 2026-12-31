using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Pure helper encapsulating persistence rules for the startup clinical/regulatory disclaimer dialog.
/// Stores a versioned acknowledgement token via <see cref="IAppSettingsService"/> so users can opt out
/// of seeing the notice on subsequent launches while allowing future notice revisions to re-prompt cleanly.
/// </summary>
public static class StartupNoticePreferences
{
    /// <summary>
    /// Settings key persisted in <see cref="IAppSettingsService"/> (browser <c>localStorage</c> on WebAssembly
    /// or MAUI <c>Preferences.Default</c> on WinUI).
    /// </summary>
    public const string SettingKey = "dentalai-startup-notice-dismissed";

    /// <summary>
    /// Version token representing the current regulatory notice text.
    /// Increment this token if the legal/clinical notice changes materially and users should re-acknowledge it.
    /// </summary>
    public const string CurrentNoticeVersion = "v1";

    /// <summary>
    /// Stored sentinel written when the user explicitly keeps the startup notice enabled
    /// (for example, after unchecking "Don't show again" from the Info dialog).
    /// </summary>
    private const string ShowOnLaunchValue = "show";

    /// <summary>
    /// Determines whether the startup clinical/regulatory disclaimer should automatically open on app launch.
    /// </summary>
    /// <param name="settings">Application settings store to read the persisted preference from.</param>
    /// <returns>
    /// <c>true</c> if the user has not dismissed the current notice version (<see cref="CurrentNoticeVersion"/>);
    /// <c>false</c> if the current notice version was previously dismissed.
    /// </returns>
    public static async Task<bool> ShouldShowOnLaunchAsync(IAppSettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Read the stored token; any missing, cleared, or outdated version value prompts the user on launch.
        var stored = await settings.GetAsync(SettingKey);
        return !IsDismissedValue(stored);
    }

    /// <summary>
    /// Persists the user's choice for whether to hide the disclaimer on future launches.
    /// </summary>
    /// <param name="settings">Application settings store to persist the preference to.</param>
    /// <param name="dontShowAgain">
    /// <c>true</c> to suppress automatic launch display for <see cref="CurrentNoticeVersion"/>;
    /// <c>false</c> to ensure the notice displays again at next launch.
    /// </param>
    public static Task SaveDontShowAgainAsync(IAppSettingsService settings, bool dontShowAgain)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Persist the current version token when dismissed, or an explicit "show" sentinel when re-enabled.
        var value = dontShowAgain ? CurrentNoticeVersion : ShowOnLaunchValue;
        return settings.SetAsync(SettingKey, value);
    }

    /// <summary>
    /// Evaluates whether a raw persisted preference string marks the current notice version as dismissed.
    /// </summary>
    /// <param name="storedValue">Raw string retrieved from <see cref="IAppSettingsService"/>, or <c>null</c>.</param>
    /// <returns><c>true</c> when <paramref name="storedValue"/> matches <see cref="CurrentNoticeVersion"/>.</returns>
    public static bool IsDismissedValue(string? storedValue) =>
        string.Equals(storedValue?.Trim(), CurrentNoticeVersion, StringComparison.OrdinalIgnoreCase);
}
