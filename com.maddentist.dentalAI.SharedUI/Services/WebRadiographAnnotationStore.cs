using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed class WebRadiographAnnotationStore(IJSRuntime js) : IRadiographAnnotationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public event Action? StoreChanged;

    public event Func<string, Task>? OpenStudyRequested;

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

    public async Task<IReadOnlyList<RadiographRecordSummary>> ListSummariesAsync()
    {
        try
        {
            var items = await js.InvokeAsync<List<string>?>("appInterop.listAnnotationRecords");
            if (items is null || items.Count == 0) return [];

            var summaries = new List<RadiographRecordSummary>(items.Count);
            foreach (var json in items)
            {
                if (string.IsNullOrWhiteSpace(json)) continue;
                try
                {
                    var rec = JsonSerializer.Deserialize<RadiographRecord>(json, JsonOptions);
                    if (rec is null) continue;
                    int modCount = rec.Results.Count(t => t.IsModified);
                    if (modCount <= 0) continue;
                    summaries.Add(new RadiographRecordSummary(
                        rec.ImageHash,
                        rec.FileName,
                        modCount,
                        rec.UpdatedAt));
                }
                catch (JsonException)
                {
                    // Skip malformed entry
                }
            }

            summaries.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
            return summaries;
        }
        catch (JSException)
        {
            return [];
        }
    }

    public async Task<PickedRadiograph?> LoadRadiographAsync(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return null;

        try
        {
            var cached = await js.InvokeAsync<PickedRadiograph?>("appInterop.getAnnotationImage", imageHash);
            if (cached is { Bytes.Length: > 0 })
            {
                return cached;
            }
        }
        catch (JSException)
        {
            // Fall through to SourcePath lookup
        }

        var record = await GetAsync(imageHash);
        if (!string.IsNullOrWhiteSpace(record?.SourcePath))
        {
            try
            {
                var fromFs = await js.InvokeAsync<PickedRadiograph?>("fileBrowserInterop.readImage", record.SourcePath);
                if (fromFs is { Bytes.Length: > 0 })
                {
                    return fromFs;
                }
            }
            catch (JSException)
            {
                // Root folder handle not active or file moved
            }
        }

        return null;
    }

    public async Task SaveAsync(RadiographRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.ImageHash)) return;

        try
        {
            var json = JsonSerializer.Serialize(record, JsonOptions);
            await js.InvokeVoidAsync("appInterop.saveAnnotationRecord", record.ImageHash, json, record.FileName);
            StoreChanged?.Invoke();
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
            StoreChanged?.Invoke();
        }
        catch (JSException)
        {
            // IndexedDB deletion is best-effort
        }
    }

    public async Task ClearAllAsync()
    {
        try
        {
            await js.InvokeVoidAsync("appInterop.clearAnnotationRecords");
            StoreChanged?.Invoke();
        }
        catch (JSException)
        {
            // IndexedDB clear is best-effort
        }
    }

    public Task RequestOpenStudyAsync(string imageHash) =>
        OpenStudyRequested is not null ? OpenStudyRequested.Invoke(imageHash) : Task.CompletedTask;
}
