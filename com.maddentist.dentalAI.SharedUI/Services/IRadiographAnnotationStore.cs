using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Persists clinician edits made in Editor Mode per radiograph (keyed by image SHA-256 content hash),
/// lists studies with pending modifications across sessions, and coordinates reopening them.
/// Backed by IndexedDB on WebAssembly and JSON files in <c>FileSystem.AppDataDirectory</c> on WinUI.
/// </summary>
public interface IRadiographAnnotationStore
{
    /// <summary>
    /// Raised whenever a study record is saved, deleted, or cleared so UI components
    /// (such as the top-bar Pending Modifications badge and the active workspace) stay synchronized.
    /// </summary>
    event Action? StoreChanged;

    /// <summary>
    /// Raised when the user selects a study from the Pending Modifications dialog to open it in the workspace.
    /// </summary>
    event Func<string, Task>? OpenStudyRequested;

    /// <summary>
    /// Retrieves the full saved <see cref="RadiographRecord"/> for a radiograph hash, or <c>null</c> if unmodified.
    /// </summary>
    /// <param name="imageHash">Lowercase SHA-256 hex digest of the radiograph image bytes.</param>
    Task<RadiographRecord?> GetAsync(string imageHash);

    /// <summary>
    /// Lists lightweight summaries of all stored studies that have at least one modified tooth,
    /// sorted from most recently modified to oldest.
    /// </summary>
    Task<IReadOnlyList<RadiographRecordSummary>> ListSummariesAsync();

    /// <summary>
    /// Reloads the radiograph image bytes for a previously saved study so it can be reopened directly
    /// from the Pending Modifications dialog.
    /// </summary>
    /// <param name="imageHash">SHA-256 hash identifying the stored study.</param>
    /// <returns>The loaded <see cref="PickedRadiograph"/>, or <c>null</c> if the source image is unavailable.</returns>
    Task<PickedRadiograph?> LoadRadiographAsync(string imageHash);

    /// <summary>
    /// Creates or overwrites the persisted annotation record for a radiograph and notifies subscribers.
    /// </summary>
    /// <param name="record">Complete snapshot including both original AI results and edited results.</param>
    Task SaveAsync(RadiographRecord record);

    /// <summary>
    /// Removes the persisted annotation record (and any cached image blob on Web) for a single radiograph.
    /// </summary>
    /// <param name="imageHash">SHA-256 hash identifying the study to discard.</param>
    Task DeleteAsync(string imageHash);

    /// <summary>
    /// Removes all persisted annotation records and cached study images across the store.
    /// </summary>
    Task ClearAllAsync();

    /// <summary>
    /// Signals the workspace to load and restore the specified pending study.
    /// </summary>
    /// <param name="imageHash">SHA-256 hash of the pending study to open.</param>
    Task RequestOpenStudyAsync(string imageHash);
}
