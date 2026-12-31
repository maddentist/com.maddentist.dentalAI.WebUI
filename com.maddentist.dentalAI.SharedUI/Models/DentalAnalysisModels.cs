using System.Text.Json.Serialization;

namespace com.maddentist.dentalAI.SharedUI.Models;

/// <summary>
/// Enumeration of dental pathologies detected by the secondary pathology segmentation model
/// (<c>disease_seg.onnx</c>) or Tier 2/3 tooth-crop classifier (<c>disease_crop_cls.onnx</c>).
/// The integer values match the exact class indices exported from the DENTEX training pipeline.
/// </summary>
public enum PathologyKind
{
    /// <summary>Tooth prevented from fully erupting (DENTEX class index 0).</summary>
    Impacted = 0,

    /// <summary>Dental caries / decay not yet reaching deep dentin or pulp (DENTEX class index 1).</summary>
    Caries = 1,

    /// <summary>Radiolucency or lesion located around the root apex (DENTEX class index 2).</summary>
    PeriapicalLesion = 2,

    /// <summary>Advanced carious lesion approaching or involving the pulp chamber (DENTEX class index 3).</summary>
    DeepCaries = 3
}

/// <summary>
/// Spatial Grad-CAM lesion activation overlay aligned to a tooth's native radiograph crop region,
/// highlighting where on the crown or periapical root area the classifier detected the pathology.
/// </summary>
/// <param name="X1">Left edge of the heatmap overlay in native radiograph pixels.</param>
/// <param name="Y1">Top edge of the heatmap overlay in native radiograph pixels.</param>
/// <param name="X2">Right edge of the heatmap overlay in native radiograph pixels.</param>
/// <param name="Y2">Bottom edge of the heatmap overlay in native radiograph pixels.</param>
/// <param name="DataUrl">Semi-transparent PNG data URL rendered inside the radiograph SVG overlay.</param>
public sealed record LesionHeatmap(
    float X1,
    float Y1,
    float X2,
    float Y2,
    string DataUrl);

/// <summary>
/// Represents a single pathology finding associated with a tooth, originating either from
/// AI inference or from a clinician's manual override in Editor Mode.
/// </summary>
/// <param name="Kind">Strongly typed pathology category.</param>
/// <param name="Name">Neutral English label (used for serialization/fallback; UI uses <c>ILocalizationService</c>).</param>
/// <param name="Score">Model confidence in <c>[0..1]</c> for AI findings, or <c>1.0</c> for manual additions.</param>
/// <param name="IsManual">True when the pathology was manually added by the clinician rather than inferred by the model.</param>
/// <param name="Heatmap">Optional Grad-CAM spatial lesion heatmap (omitted from persisted annotation storage).</param>
public sealed record ToothPathology(
    PathologyKind Kind,
    string Name,
    float Score,
    bool IsManual = false,
    [property: JsonIgnore] LesionHeatmap? Heatmap = null);

/// <summary>
/// Natural pixel dimensions and optional identity metadata of a radiograph drawn onto the HTML canvas.
/// </summary>
/// <param name="Width">Natural radiograph image width in pixels.</param>
/// <param name="Height">Natural radiograph image height in pixels.</param>
/// <param name="ContentHash">Optional lowercase SHA-256 hex digest of the raw file bytes (populated for single-file inputs).</param>
/// <param name="FileName">Optional original filename reported by the browser file input.</param>
public sealed record ImageDimensions(
    int Width,
    int Height,
    string? ContentHash = null,
    string? FileName = null);

/// <summary>
/// A 2D coordinate in native radiograph image pixel space (<c>0..ImageWidth</c>, <c>0..ImageHeight</c>).
/// </summary>
/// <param name="X">Horizontal coordinate in image pixels from the left edge.</param>
/// <param name="Y">Vertical coordinate in image pixels from the top edge.</param>
public sealed record Point2D(float X, float Y);

/// <summary>
/// Raw single-instance output returned by the JavaScript YOLO11-seg ONNX inference pipeline
/// before FDI and pathology detections are merged into per-tooth records.
/// </summary>
/// <param name="ClassId">Zero-based class index from the model output tensor.</param>
/// <param name="Score">Confidence score after threshold filtering and Non-Maximum Suppression (NMS).</param>
/// <param name="X1">Left edge of the axis-aligned bounding box in native image pixels.</param>
/// <param name="Y1">Top edge of the axis-aligned bounding box in native image pixels.</param>
/// <param name="X2">Right edge of the axis-aligned bounding box in native image pixels.</param>
/// <param name="Y2">Bottom edge of the axis-aligned bounding box in native image pixels.</param>
/// <param name="Polygon">Ordered outer contour vertices traced from the decoded segmentation mask.</param>
public sealed record Detection(
    int ClassId,
    float Score,
    float X1,
    float Y1,
    float X2,
    float Y2,
    List<Point2D> Polygon
);

/// <summary>
/// Consolidated clinical state for a single permanent tooth slot in the 32-tooth FDI dental chart
/// (<c>11..18</c>, <c>21..28</c>, <c>31..38</c>, <c>41..48</c>).
/// </summary>
/// <param name="Fdi">Two-digit FDI World Dental Federation tooth notation (e.g., <c>"46"</c>).</param>
/// <param name="Status">Neutral English clinical summary (e.g., <c>"Sound"</c>, <c>"Absent"</c>, or pathology list).</param>
/// <param name="IsPresent">True if the tooth is present on the radiograph (AI-detected or manually added).</param>
/// <param name="IsSound">True if the tooth is present and has zero associated pathologies.</param>
/// <param name="ToothScore">AI detection confidence in <c>[0..1]</c>, or <c>1.0</c> for manually entered/traced teeth.</param>
/// <param name="X1">Left edge of the tooth bounding box in native image pixels.</param>
/// <param name="Y1">Top edge of the tooth bounding box in native image pixels.</param>
/// <param name="X2">Right edge of the tooth bounding box in native image pixels.</param>
/// <param name="Y2">Bottom edge of the tooth bounding box in native image pixels.</param>
/// <param name="Polygon">Segmentation polygon vertices in native image pixel coordinates.</param>
/// <param name="Pathologies">Zero or more pathologies associated with this tooth, ordered by priority/confidence.</param>
/// <param name="IsModified">True when this tooth differs from the original AI inference (presence, FDI, geometry, or pathologies).</param>
/// <param name="IsManualContour">True when the contour polygon and bounding box were traced manually in Editor Mode.</param>
public sealed record ToothResult(
    string Fdi,
    string Status,
    bool IsPresent,
    bool IsSound,
    float ToothScore,
    float X1,
    float Y1,
    float X2,
    float Y2,
    List<Point2D> Polygon,
    IReadOnlyList<ToothPathology> Pathologies,
    bool IsModified = false,
    bool IsManualContour = false
)
{
    /// <summary>
    /// True when the tooth has a valid non-empty bounding box on the radiograph.
    /// Manually added teeth marked Present without a traced contour return <c>false</c>.
    /// </summary>
    public bool HasGeometry => X2 > X1 && Y2 > Y1;
}

/// <summary>
/// Persisted per-radiograph study snapshot storing both the baseline AI inference results
/// and the clinician's edited chart so edits survive across sessions and can be diffed or reset.
/// </summary>
/// <param name="ImageHash">Lowercase SHA-256 hex digest of the radiograph bytes, used as the unique study key.</param>
/// <param name="FileName">Original filename of the radiograph for display in the Pending Modifications dialog.</param>
/// <param name="ImageWidth">Natural width of the radiograph in pixels at the time of analysis.</param>
/// <param name="ImageHeight">Natural height of the radiograph in pixels at the time of analysis.</param>
/// <param name="UpdatedAt">UTC timestamp of the most recent clinician modification.</param>
/// <param name="OriginalResults">Unmodified 32-tooth baseline produced by AI inference, used for diffing and Reset operations.</param>
/// <param name="Results">Current 32-tooth chart including all clinician edits, reassignments, and manually traced contours.</param>
/// <param name="SourcePath">Optional host path (full OS path on WinUI, or folder-relative path on Web) used to reopen the study.</param>
public sealed record RadiographRecord(
    string ImageHash,
    string? FileName,
    int ImageWidth,
    int ImageHeight,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ToothResult> OriginalResults,
    IReadOnlyList<ToothResult> Results,
    string? SourcePath = null
);

/// <summary>
/// Lightweight projection of a persisted <see cref="RadiographRecord"/> used by the global
/// top-bar Pending Modifications badge and review dialog without keeping full polygons in memory.
/// </summary>
/// <param name="ImageHash">Unique SHA-256 content hash identifying the study.</param>
/// <param name="FileName">Original filename of the radiograph, if available.</param>
/// <param name="ModifiedToothCount">Number of teeth in this study currently flagged as modified.</param>
/// <param name="UpdatedAt">UTC timestamp of the latest saved modification.</param>
public sealed record RadiographRecordSummary(
    string ImageHash,
    string? FileName,
    int ModifiedToothCount,
    DateTimeOffset UpdatedAt
);
