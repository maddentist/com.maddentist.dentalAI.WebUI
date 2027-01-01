namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Describes which export and sharing targets are available on the active host platform
/// (WebAssembly browser vs. Windows WinUI 3 desktop).
/// </summary>
/// <param name="CanCopyToClipboard">Always <c>true</c> across both WebAssembly and WinUI hosts.</param>
/// <param name="CanSaveToFile"><c>true</c> exclusively on WinUI 3 desktop (native Windows Save dialog); <c>false</c> on WebAssembly.</param>
/// <param name="CanNativeShare"><c>true</c> when the host exposes a native OS/browser Share sheet (Windows Share on WinUI, Web Share API on supported browsers).</param>
/// <param name="CanSavePdf"><c>true</c> on WinUI 3 desktop where WebView2 exports vector-sharp <c>.pdf</c> files directly via <c>PrintToPdfAsync</c>.</param>
/// <param name="CanSharePdf"><c>true</c> on WinUI 3 desktop where a generated <c>.pdf</c> can be sent directly through the native Windows Share sheet.</param>
public sealed record ShareExportCapabilities(
    bool CanCopyToClipboard,
    bool CanSaveToFile,
    bool CanNativeShare,
    bool CanSavePdf = false,
    bool CanSharePdf = false);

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
/// Cross-platform abstraction for sharing and exporting structured clinical data (HL7 FHIR JSON and
/// printable/PDF clinical summary sheets) using host-appropriate targets.
/// </summary>
public interface IShareExportService
{
    /// <summary>
    /// Probes which sharing targets are supported in the current runtime environment.
    /// </summary>
    /// <returns>Host capability flags used by Share dialogs to adapt their available targets.</returns>
    Task<ShareExportCapabilities> GetCapabilitiesAsync();

    /// <summary>
    /// Copies <paramref name="content"/> to the system clipboard.
    /// </summary>
    /// <param name="content">UTF-8 text payload (e.g., HL7 FHIR JSON or plain-text clinical summary) to copy.</param>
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

    /// <summary>
    /// Exports the currently mounted <c>#dentalai-print-root</c> clinical summary sheet directly to an A4
    /// vector PDF file via the native OS Save File picker (WinUI desktop only).
    /// </summary>
    /// <param name="suggestedFileName">Suggested default <c>.pdf</c> filename.</param>
    /// <returns>Operation outcome including the saved PDF path on success.</returns>
    Task<ShareExportResult> SavePdfFromPrintRootAsync(string suggestedFileName);

    /// <summary>
    /// Exports the currently mounted <c>#dentalai-print-root</c> clinical summary sheet to a temporary A4
    /// PDF and opens the native OS Share sheet (WinUI desktop only).
    /// </summary>
    /// <param name="suggestedFileName">Suggested <c>.pdf</c> attachment filename.</param>
    /// <param name="title">Localized share sheet title.</param>
    /// <returns>Operation outcome.</returns>
    Task<ShareExportResult> SharePdfFromPrintRootAsync(string suggestedFileName, string title);

    /// <summary>
    /// Saves raw PNG image bytes (such as a de-identified, metadata-stripped panoramic radiograph
    /// for AI training) via the native OS Save File picker on WinUI 3 desktop.
    /// </summary>
    /// <param name="pngBytes">Metadata-free PNG file bytes.</param>
    /// <param name="suggestedFileName">Neutral anonymized default filename (e.g., <c>"opg_deidentified_a1b2c3d4.png"</c>).</param>
    /// <returns>Operation outcome including destination path on success.</returns>
    Task<ShareExportResult> SavePngBytesAsync(byte[] pngBytes, string suggestedFileName);
}
