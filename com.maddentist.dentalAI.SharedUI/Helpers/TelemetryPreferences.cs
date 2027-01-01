using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Persists the user's explicit opt-in consent preference for anonymous, zero-PHI remote
/// diagnostics and usage telemetry. Defaults to <c>false</c> (strictly opt-in).
/// </summary>
public static class TelemetryPreferences
{
    /// <summary>Settings key storing whether anonymous remote telemetry is enabled (<c>"true"</c>/<c>"false"</c>).</summary>
    public const string TelemetryEnabledKey = "dentalai.telemetry.enabled";

    /// <summary>
    /// Reads the saved opt-in telemetry preference (defaults to <c>false</c> when unset or invalid).
    /// </summary>
    /// <param name="settings">Host settings service (<c>localStorage</c> on WebUI, <c>Preferences</c> on WinUI).</param>
    /// <returns><c>true</c> only when the user has explicitly opted in; otherwise <c>false</c>.</returns>
    public static async Task<bool> IsEnabledAsync(IAppSettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var raw = await settings.GetAsync(TelemetryEnabledKey);
        return string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Persists the user's opt-in telemetry choice.</summary>
    /// <param name="settings">Host settings service.</param>
    /// <param name="enabled"><c>true</c> to opt in; <c>false</c> to disable and remain 100% offline.</param>
    public static async Task SaveEnabledAsync(IAppSettingsService settings, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await settings.SetAsync(TelemetryEnabledKey, enabled ? "true" : "false");
    }
}
