using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// WinUI 3 / .NET MAUI implementation of <see cref="IAppSettingsService"/> backed by
/// Windows native <see cref="Preferences.Default"/> application settings storage.
/// </summary>
public sealed class WinUIAppSettingsService : IAppSettingsService
{
    /// <inheritdoc />
    public Task<string?> GetAsync(string key)
    {
        var value = Preferences.Default.Get(key, string.Empty);
        return Task.FromResult<string?>(string.IsNullOrEmpty(value) ? null : value);
    }

    /// <inheritdoc />
    public Task SetAsync(string key, string value)
    {
        Preferences.Default.Set(key, value);
        return Task.CompletedTask;
    }
}
