using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Manages an anonymous, randomly generated per-installation client identifier persisted via
/// <see cref="IAppSettingsService"/> (<c>localStorage</c> on WebAssembly, <c>Preferences</c> on WinUI).
/// Enables server-side deduplication so repeated submissions from the same installation for a given
/// radiograph keep only the most recent annotations without collecting any personal identifiers.
/// </summary>
public static class ClientIdentityPreferences
{
    /// <summary>Preference key storing the anonymous installation UUID.</summary>
    public const string ClientIdKey = "dentalai.clientId";

    /// <summary>
    /// Returns the persisted anonymous client UUID, generating and saving a new one on first run.
    /// </summary>
    /// <param name="settings">Platform key/value settings store.</param>
    /// <returns>Lowercase hyphenated UUID string.</returns>
    public static async Task<string> GetOrCreateClientIdAsync(IAppSettingsService settings)
    {
        var existing = await settings.GetAsync(ClientIdKey).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(existing) && Guid.TryParse(existing, out var parsed))
        {
            return parsed.ToString("D");
        }

        var generated = Guid.NewGuid().ToString("D");
        await settings.SetAsync(ClientIdKey, generated).ConfigureAwait(false);
        return generated;
    }
}
