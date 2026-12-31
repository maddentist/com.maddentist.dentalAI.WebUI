using System.Text.RegularExpressions;
using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Pure helper managing local persistence of verified Buy Me a Coffee supporter status and
/// client-side email normalization/validation prior to one-time verification.
/// </summary>
/// <remarks>
/// Privacy guarantee: Only a boolean unlocked flag (<c>"true"</c>/<c>"false"</c>) is persisted in
/// <see cref="IAppSettingsService"/>. The user's email address is NEVER written to local settings,
/// files, or browser storage.
/// </remarks>
public static partial class SupporterPreferences
{
    /// <summary>Settings key storing whether this device has unlocked supporter status (<c>"true"</c>).</summary>
    public const string SupporterUnlockedKey = "dentalai.supporter.unlocked";

    /// <summary>RFC 5321 maximum length of an email address.</summary>
    private const int MaxEmailLength = 254;

    /// <summary>Compiled practical email syntax check.</summary>
    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    /// <summary>
    /// Normalizes and validates a candidate email address before sending a one-time verification request.
    /// </summary>
    /// <param name="rawEmail">Raw email input entered by the user.</param>
    /// <returns>Trimmed lowercase email string when valid; otherwise <c>null</c>.</returns>
    public static string? NormalizeAndValidateEmail(string? rawEmail)
    {
        if (string.IsNullOrWhiteSpace(rawEmail))
        {
            return null;
        }

        var normalized = rawEmail.Trim().ToLowerInvariant();
        if (normalized.Length > MaxEmailLength || !EmailRegex().IsMatch(normalized))
        {
            return null;
        }

        return normalized;
    }

    /// <summary>
    /// Reads the locally persisted supporter unlocked flag (100% offline, zero network calls).
    /// </summary>
    /// <param name="settings">Host settings service (<c>localStorage</c> on WebUI, <c>Preferences</c> on WinUI).</param>
    /// <returns><c>true</c> if supporter status was previously verified on this device; otherwise <c>false</c>.</returns>
    public static async Task<bool> IsUnlockedAsync(IAppSettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var raw = await settings.GetAsync(SupporterUnlockedKey);
        return string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Persists the local supporter unlocked boolean flag without storing any personal identifier or email.
    /// </summary>
    /// <param name="settings">Host settings service.</param>
    /// <param name="unlocked"><c>true</c> to mark this device as verified supporter; <c>false</c> to clear.</param>
    public static async Task SaveUnlockedAsync(IAppSettingsService settings, bool unlocked)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await settings.SetAsync(SupporterUnlockedKey, unlocked ? "true" : "false");
    }
}
