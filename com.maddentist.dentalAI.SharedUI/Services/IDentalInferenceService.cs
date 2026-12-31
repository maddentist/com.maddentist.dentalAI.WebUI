using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.AspNetCore.Components;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Coordinates client-side ONNX Runtime Web model loading, radiograph rendering onto an HTML canvas,
/// and dual-model YOLO11-seg inference (32-class FDI teeth + 4-class dental pathologies).
/// </summary>
public interface IDentalInferenceService
{
    /// <summary>
    /// True once both ONNX segmentation sessions (<c>teeth_fdi_seg.onnx</c> and <c>disease_seg.onnx</c>)
    /// have been loaded and cached in memory.
    /// </summary>
    bool IsLoaded { get; }

    /// <summary>
    /// Loads and warms up both ONNX segmentation models if not already loaded.
    /// </summary>
    /// <param name="onProgress">Optional async callback invoked with localized status messages for the busy overlay.</param>
    Task EnsureModelsLoadedAsync(Func<string, Task>? onProgress = null);

    /// <summary>
    /// Decodes the image currently selected in an HTML <c>&lt;input type="file"&gt;</c>, draws it at
    /// full natural resolution onto the target canvas, and returns its dimensions and content hash.
    /// </summary>
    /// <param name="fileInput">Reference to the HTML file input element.</param>
    /// <param name="canvas">Reference to the target HTML canvas element.</param>
    Task<ImageDimensions?> LoadRadiographToCanvasAsync(ElementReference fileInput, ElementReference canvas);

    /// <summary>
    /// Decodes raw image bytes (from the folder browser, native picker, or pending study reopen) and
    /// draws the radiograph at full natural resolution onto the target canvas.
    /// </summary>
    /// <param name="bytes">Raw encoded image file bytes (PNG, JPEG, WebP, BMP, etc.).</param>
    /// <param name="contentType">MIME type used to construct the browser Blob (e.g., <c>image/png</c>).</param>
    /// <param name="canvas">Reference to the target HTML canvas element.</param>
    Task<ImageDimensions?> LoadRadiographBytesToCanvasAsync(byte[] bytes, string contentType, ElementReference canvas);

    /// <summary>
    /// Executes both YOLO11-seg models against the radiograph currently drawn on <paramref name="canvas"/>
    /// and merges tooth detections with pathology detections via bounding-box IoU overlap.
    /// </summary>
    /// <param name="canvas">Reference to the HTML canvas holding the loaded panoramic radiograph.</param>
    /// <param name="onProgress">Optional async callback invoked at each inference stage with localized messages.</param>
    /// <returns>Ordered 32-element list covering every permanent FDI tooth (<c>11..18, 21..28, 31..38, 41..48</c>).</returns>
    Task<IReadOnlyList<ToothResult>> AnalyzeRadiographAsync(
        ElementReference canvas,
        Func<string, Task>? onProgress = null);

    /// <summary>
    /// Loads and caches the synced model training metadata (<c>models_metadata.json</c>) and
    /// optional evaluation reports (<c>fdi_eval_report.json</c>, <c>disease_eval_report.json</c>)
    /// from <c>wwwroot/models/</c> for display in the Model Information dialog.
    /// </summary>
    /// <returns>Combined <see cref="ModelBundleInfo"/> (properties are <c>null</c> when files are absent).</returns>
    Task<ModelBundleInfo> GetModelInfoAsync();
}
