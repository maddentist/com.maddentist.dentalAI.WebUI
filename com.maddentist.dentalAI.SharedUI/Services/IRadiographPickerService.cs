namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Container for a radiograph file loaded into memory from the folder browser, native picker,
/// or pending-study store.
/// </summary>
/// <param name="FileName">Display filename including extension (e.g., <c>"train_42.png"</c>).</param>
/// <param name="ContentType">MIME type of the image bytes (e.g., <c>"image/png"</c>).</param>
/// <param name="Bytes">Raw encoded image file bytes used both for canvas rendering and SHA-256 hashing.</param>
/// <param name="SourcePath">Optional host path (full OS path on WinUI, root-relative path on Web) for reopening studies.</param>
public sealed record PickedRadiograph(
    string FileName,
    string ContentType,
    byte[] Bytes,
    string? SourcePath = null);

/// <summary>
/// Provides a single-file fallback radiograph picker for hosts where the standard HTML
/// <c>&lt;input type="file"&gt;</c> is bypassed (WinUI WebView2) or unavailable.
/// </summary>
public interface IRadiographPickerService
{
    /// <summary>
    /// True when the host uses a native OS picker dialog (WinUI <c>FileOpenPicker</c>) rather than
    /// an HTML <c>&lt;input type="file"&gt;</c> element.
    /// </summary>
    bool UsesNativePicker { get; }

    /// <summary>
    /// Opens the host's native single-file picker and reads the chosen radiograph into memory,
    /// returning <c>null</c> if the user cancels.
    /// </summary>
    Task<PickedRadiograph?> PickRadiographAsync();
}
