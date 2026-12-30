using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.WinUI.Services;

public sealed class WinUIAppSettingsService : IAppSettingsService
{
    public Task<string?> GetAsync(string key)
    {
        var value = Preferences.Default.Get(key, string.Empty);
        return Task.FromResult<string?>(string.IsNullOrEmpty(value) ? null : value);
    }

    public Task SetAsync(string key, string value)
    {
        Preferences.Default.Set(key, value);
        return Task.CompletedTask;
    }
}
