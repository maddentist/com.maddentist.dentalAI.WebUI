using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Blazor WebAssembly implementation of <see cref="IRadiographAnnotationStore"/> backed by browser
/// IndexedDB (<c>dentalai-annotations-db</c>) through <c>appInterop.js</c>.
/// Stores serialized <see cref="RadiographRecord"/> JSON in the <c>records</c> object store and
/// caches the binary radiograph Blob in a separate <c>images</c> object store so pending studies
/// can be reopened across browser sessions without bloating summary queries.
/// </summary>
/// <param name="js">Blazor JavaScript runtime used to call IndexedDB helpers in <c>appInterop.js</c>.</param>
public sealed class WebRadiographAnnotationStore(IJSRuntime js) : IRadiographAnnotationStore
{
    /// <summary>Shared camelCase JSON serializer options matching WinUI's on-disk schema.</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public event Action? StoreChanged;

    /// <inheritdoc />
    public event Func<string, Task>? OpenStudyRequested;

    /// <inheritdoc />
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
            DentalExceptionTelemetry.RecordWarning(nameof(WebRadiographAnnotationStore), "get_annotation", ex);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RadiographRecordSummary>> ListSummariesAsync()
    {
        try
        {
            // Fetch all JSON records (never touching the binary 'images' store) for fast startup checks.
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

                    // Surface both edited and unedited studies so any completed inference can be sent for review.
                    int modCount = rec.Results.Count(t => t.IsModified);

                    summaries.Add(new RadiographRecordSummary(
                        rec.ImageHash,
                        rec.FileName,
                        modCount,
                        rec.UpdatedAt));
                }
                catch (JsonException ex)
                {
                    DentalExceptionTelemetry.RecordWarning(nameof(WebRadiographAnnotationStore), "parse_annotation_summary", ex);
                    // Skip any corrupted entry without breaking the pending list.
                }
            }

            // Order newest edits first for quick clinician review.
            summaries.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
            return summaries;
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WebRadiographAnnotationStore), "list_summaries", ex);
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<PickedRadiograph?> LoadRadiographAsync(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return null;

        // Primary path: reload the cached binary Blob directly from IndexedDB (works for single-file picks too).
        try
        {
            var cached = await js.InvokeAsync<PickedRadiograph?>("appInterop.getAnnotationImage", imageHash);
            if (cached is { Bytes.Length: > 0 })
            {
                return cached;
            }
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WebRadiographAnnotationStore), "load_cached_image", ex);
            // Fall through to File System Access API path lookup below.
        }

        // Fallback path: if an active File System Access root folder is open, read from the saved relative path.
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
                // Root folder handle is not active or the file was moved/renamed.
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async Task SaveAsync(RadiographRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.ImageHash)) return;

        try
        {
            // Persist JSON metadata/edits; appInterop.js also caches the active image Blob once if not yet stored.
            var json = JsonSerializer.Serialize(record, JsonOptions);
            await js.InvokeVoidAsync("appInterop.saveAnnotationRecord", record.ImageHash, json, record.FileName);
            StoreChanged?.Invoke();
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WebRadiographAnnotationStore), "save_annotation", ex);
            // IndexedDB storage is best-effort.
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return;

        try
        {
            // Deletes both the JSON record and its corresponding cached Blob in one IndexedDB transaction.
            await js.InvokeVoidAsync("appInterop.deleteAnnotationRecord", imageHash);
            StoreChanged?.Invoke();
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WebRadiographAnnotationStore), "delete_annotation", ex);
            // IndexedDB deletion is best-effort.
        }
    }

    /// <inheritdoc />
    public async Task ClearAllAsync()
    {
        try
        {
            await js.InvokeVoidAsync("appInterop.clearAnnotationRecords");
            StoreChanged?.Invoke();
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(WebRadiographAnnotationStore), "clear_annotations", ex);
            // IndexedDB clear is best-effort.
        }
    }

    /// <inheritdoc />
    public Task RequestOpenStudyAsync(string imageHash) =>
        OpenStudyRequested is not null ? OpenStudyRequested.Invoke(imageHash) : Task.CompletedTask;
}
