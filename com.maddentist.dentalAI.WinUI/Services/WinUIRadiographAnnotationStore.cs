using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// WinUI 3 / .NET MAUI implementation of <see cref="IRadiographAnnotationStore"/>.
/// Persists one atomic JSON file per modified radiograph under
/// <c>FileSystem.AppDataDirectory\annotations\&lt;sha256&gt;.json</c> and stores the original
/// filesystem <see cref="RadiographRecord.SourcePath"/> so large PNGs are reopened directly
/// from disk without duplicating tens of megabytes per study.
/// </summary>
public sealed class WinUIRadiographAnnotationStore : IRadiographAnnotationStore, IDisposable
{
    /// <summary>Shared camelCase JSON serializer options matching the WebAssembly IndexedDB schema.</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Local application data subfolder holding per-study JSON annotation files.</summary>
    private readonly string _annotationsDir =
        Path.Combine(FileSystem.AppDataDirectory, "annotations");

    /// <summary>Serializes concurrent file writes/deletes so rapid Editor Mode clicks never race on disk.</summary>
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    /// <inheritdoc />
    public event Action? StoreChanged;

    /// <inheritdoc />
    public event Func<string, Task>? OpenStudyRequested;

    /// <inheritdoc />
    public async Task<RadiographRecord?> GetAsync(string imageHash)
    {
        var path = GetRecordPath(imageHash);
        if (path is null || !File.Exists(path)) return null;

        try
        {
            var json = await File.ReadAllTextAsync(path);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize<RadiographRecord>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WinUIRadiographAnnotationStore), "get_annotation", ex);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RadiographRecordSummary>> ListSummariesAsync()
    {
        if (!Directory.Exists(_annotationsDir)) return [];

        // Run filesystem enumeration and JSON parsing off the UI thread.
        return await Task.Run(() =>
        {
            var summaries = new List<RadiographRecordSummary>();
            try
            {
                foreach (var file in Directory.EnumerateFiles(_annotationsDir, "*.json"))
                {
                    try
                    {
                        var json = File.ReadAllText(file);
                        if (string.IsNullOrWhiteSpace(json)) continue;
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
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        DentalExceptionTelemetry.RecordWarning(nameof(WinUIRadiographAnnotationStore), "parse_annotation_summary", ex);
                        // Skip unreadable or malformed JSON files without failing the entire list.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DentalExceptionTelemetry.RecordWarning(nameof(WinUIRadiographAnnotationStore), "list_summaries", ex);
                return [];
            }

            // Sort newest modifications first.
            summaries.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
            return (IReadOnlyList<RadiographRecordSummary>)summaries;
        });
    }

    /// <inheritdoc />
    public async Task<PickedRadiograph?> LoadRadiographAsync(string imageHash)
    {
        // Reload original radiograph directly from its saved disk path (avoids duplicating large PNGs).
        var record = await GetAsync(imageHash);
        if (record is null || string.IsNullOrWhiteSpace(record.SourcePath) || !File.Exists(record.SourcePath))
        {
            return null;
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(record.SourcePath);
            var ext = Path.GetExtension(record.SourcePath).ToLowerInvariant();
            var mime = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                ".tif" or ".tiff" => "image/tiff",
                _ => "image/png"
            };
            var fileName = !string.IsNullOrWhiteSpace(record.FileName)
                ? record.FileName
                : Path.GetFileName(record.SourcePath);
            return new PickedRadiograph(fileName, mime, bytes, record.SourcePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(WinUIRadiographAnnotationStore), "load_radiograph", ex);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(RadiographRecord record)
    {
        var path = GetRecordPath(record.ImageHash);
        if (path is null) return;

        await _ioLock.WaitAsync();
        string? tempPath = null;
        try
        {
            Directory.CreateDirectory(_annotationsDir);
            var json = JsonSerializer.Serialize(record, JsonOptions);

            // Atomic write using a unique temporary filename so concurrent calls cannot collide.
            tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllTextAsync(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
            tempPath = null;
            StoreChanged?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIRadiographAnnotationStore), "save_annotation", ex);
            // Local file persistence is best-effort.
        }
        finally
        {
            if (tempPath is not null && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* Ignore temp cleanup errors */ }
            }
            _ioLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string imageHash)
    {
        var path = GetRecordPath(imageHash);
        if (path is null) return;

        await _ioLock.WaitAsync();
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                StoreChanged?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIRadiographAnnotationStore), "delete_annotation", ex);
            // Ignore delete errors.
        }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task ClearAllAsync()
    {
        await _ioLock.WaitAsync();
        try
        {
            if (Directory.Exists(_annotationsDir))
            {
                foreach (var file in Directory.EnumerateFiles(_annotationsDir, "*.json"))
                {
                    File.Delete(file);
                }
                StoreChanged?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DentalExceptionTelemetry.RecordError(nameof(WinUIRadiographAnnotationStore), "clear_annotations", ex);
            // Ignore clear errors.
        }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <inheritdoc />
    public Task RequestOpenStudyAsync(string imageHash) =>
        OpenStudyRequested is not null ? OpenStudyRequested.Invoke(imageHash) : Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose() => _ioLock.Dispose();

    /// <summary>
    /// Sanitizes an image hash to alphanumeric characters only (preventing path traversal) and
    /// maps it to its JSON file path inside <see cref="_annotationsDir"/>.
    /// </summary>
    private string? GetRecordPath(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return null;
        var safeChars = imageHash.Where(char.IsLetterOrDigit).ToArray();
        if (safeChars.Length == 0) return null;
        return Path.Combine(_annotationsDir, $"{new string(safeChars)}.json");
    }
}
