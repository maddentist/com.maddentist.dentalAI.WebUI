namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Cross-platform key/value store for lightweight user preferences (such as the selected UI language).
/// Backed by browser <c>localStorage</c> on WebAssembly and MAUI <c>Preferences.Default</c> on WinUI.
/// </summary>
public interface IAppSettingsService
{
    /// <summary>
    /// Retrieves a stored string preference by key, or <c>null</c> if the key is not set.
    /// </summary>
    /// <param name="key">Unique preference key.</param>
    Task<string?> GetAsync(string key);

    /// <summary>
    /// Persists a string preference value under the specified key.
    /// </summary>
    /// <param name="key">Unique preference key.</param>
    /// <param name="value">Value to store.</param>
    Task SetAsync(string key, string value);
}
