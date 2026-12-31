namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Describes which export and sharing targets are available on the active host platform
/// (WebAssembly browser vs. Windows WinUI 3 desktop).
/// </summary>
/// <param name="CanCopyToClipboard">Always <c>true</c> across both WebAssembly and WinUI hosts.</param>
/// <param name="CanSaveToFile"><c>true</c> exclusively on WinUI 3 desktop (native Windows Save dialog); <c>false</c> on WebAssembly.</param>
/// <param name="CanNativeShare"><c>true</c> when the host exposes a native OS/browser Share sheet (Windows Share on WinUI, Web Share API on supported browsers).</param>
public sealed record ShareExportCapabilities(
    bool CanCopyToClipboard,
    bool CanSaveToFile,
    bool CanNativeShare);

/// <summary>
/// Outcome returned by an <see cref="IShareExportService"/> action.
/// </summary>
/// <param name="Succeeded"><c>true</c> if the share/copy/save operation completed successfully.</param>
/// <param name="Cancelled"><c>true</c> if the user cancelled a native picker or share sheet without error.</param>
/// <param name="Detail">Optional destination path (on save) or diagnostic error message (on failure).</param>
public sealed record ShareExportResult(
    bool Succeeded,
    bool Cancelled = false,
    string? Detail = null);

/// <summary>
/// Cross-platform abstraction for sharing and exporting structured clinical data (such as HL7 FHIR JSON)
/// using host-appropriate targets (clipboard everywhere, native file save on WinUI only, and native OS/Web Share when available).
/// </summary>
public interface IShareExportService
{
    /// <summary>
    /// Probes which sharing targets are supported in the current runtime environment.
    /// </summary>
    /// <returns>Host capability flags used by the Share dialog to adapt its available targets.</returns>
    Task<ShareExportCapabilities> GetCapabilitiesAsync();

    /// <summary>
    /// Copies <paramref name="content"/> to the system clipboard.
    /// </summary>
    /// <param name="content">UTF-8 text payload (e.g., HL7 FHIR JSON) to copy.</param>
    /// <returns>Operation outcome.</returns>
    Task<ShareExportResult> CopyToClipboardAsync(string content);

    /// <summary>
    /// Opens the native OS save dialog to write <paramref name="content"/> to disk (WinUI desktop only).
    /// </summary>
    /// <param name="content">UTF-8 text payload to save.</param>
    /// <param name="suggestedFileName">Suggested default filename (e.g., <c>"radiograph_odontogram.fhir.json"</c>).</param>
    /// <returns>Operation outcome including the saved file path on success, or <see cref="ShareExportResult.Cancelled"/> if dismissed.</returns>
    Task<ShareExportResult> SaveToFileAsync(string content, string suggestedFileName);

    /// <summary>
    /// Invokes the native OS or browser Share sheet (Windows Share flyout on WinUI, Web Share API on supported browsers).
    /// </summary>
    /// <param name="content">UTF-8 text payload to share.</param>
    /// <param name="suggestedFileName">Suggested filename when sharing as a file attachment.</param>
    /// <param name="title">Localized share sheet title.</param>
    /// <returns>Operation outcome.</returns>
    Task<ShareExportResult> ShareNativelyAsync(string content, string suggestedFileName, string title);
}
