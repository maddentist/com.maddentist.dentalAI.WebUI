using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed class WebRadiographAnnotationStore(IJSRuntime js) : IRadiographAnnotationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<RadiographRecord?> GetAsync(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return null;

        try
        {
            var json = await js.InvokeAsync<string?>("appInterop.getAnnotationRecord", imageHash);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize<RadiographRecord>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is JSException or JsonException)
        {
            return null;
        }
    }

    public async Task SaveAsync(RadiographRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.ImageHash)) return;

        try
        {
            var json = JsonSerializer.Serialize(record, JsonOptions);
            await js.InvokeVoidAsync("appInterop.saveAnnotationRecord", record.ImageHash, json);
        }
        catch (JSException)
        {
            // IndexedDB storage is best-effort
        }
    }

    public async Task DeleteAsync(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return;

        try
        {
            await js.InvokeVoidAsync("appInterop.deleteAnnotationRecord", imageHash);
        }
        catch (JSException)
        {
            // IndexedDB deletion is best-effort
        }
    }
}
