using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Blazor WebAssembly implementation of <see cref="IAppSettingsService"/> backed by browser
/// <c>localStorage</c> through <c>appInterop.js</c>.
/// </summary>
/// <param name="js">Blazor JavaScript runtime used to access <c>window.appInterop</c>.</param>
public sealed class WebAppSettingsService(IJSRuntime js) : IAppSettingsService
{
    /// <inheritdoc />
    public async Task<string?> GetAsync(string key)
    {
        try
        {
            return await js.InvokeAsync<string?>("appInterop.getSetting", key);
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WebAppSettingsService), "get_setting", ex);
            // Gracefully return null when storage is unavailable (e.g., strict privacy mode).
            return null;
        }
    }

    /// <inheritdoc />
    public async Task SetAsync(string key, string value)
    {
        try
        {
            await js.InvokeVoidAsync("appInterop.setSetting", key, value);
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WebAppSettingsService), "set_setting", ex);
            // Ignore storage quota or private-browsing exceptions.
        }
    }
}
