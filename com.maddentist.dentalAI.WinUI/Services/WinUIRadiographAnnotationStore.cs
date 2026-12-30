using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.WinUI.Services;

/// <summary>
/// Persists per-radiograph edited annotations as JSON files inside the app's
/// local Windows AppDataDirectory so modifications survive across sessions.
/// </summary>
public sealed class WinUIRadiographAnnotationStore : IRadiographAnnotationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _annotationsDir =
        Path.Combine(FileSystem.AppDataDirectory, "annotations");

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
            return null;
        }
    }

    public async Task SaveAsync(RadiographRecord record)
    {
        var path = GetRecordPath(record.ImageHash);
        if (path is null) return;

        try
        {
            Directory.CreateDirectory(_annotationsDir);
            var json = JsonSerializer.Serialize(record, JsonOptions);
            var tempPath = $"{path}.tmp";
            await File.WriteAllTextAsync(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Local file persistence is best-effort
        }
    }

    public Task DeleteAsync(string imageHash)
    {
        var path = GetRecordPath(imageHash);
        if (path is not null && File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore delete errors
            }
        }
        return Task.CompletedTask;
    }

    private string? GetRecordPath(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return null;
        var safeChars = imageHash.Where(char.IsLetterOrDigit).ToArray();
        if (safeChars.Length == 0) return null;
        return Path.Combine(_annotationsDir, $"{new string(safeChars)}.json");
    }
}
