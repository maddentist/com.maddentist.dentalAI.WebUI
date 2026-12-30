using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed class WebAppSettingsService(IJSRuntime js) : IAppSettingsService
{
    public async Task<string?> GetAsync(string key)
    {
        try
        {
            return await js.InvokeAsync<string?>("appInterop.getSetting", key);
        }
        catch (JSException)
        {
            return null;
        }
    }

    public async Task SetAsync(string key, string value)
    {
        try
        {
            await js.InvokeVoidAsync("appInterop.setSetting", key, value);
        }
        catch (JSException)
        {
            // Ignore storage errors (e.g. private browsing restrictions)
        }
    }
}
