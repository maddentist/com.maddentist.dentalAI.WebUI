using System.Text.Json.Serialization;

namespace com.maddentist.dentalAI.SharedUI.Models;

/// <summary>
/// Clinical quality tier derived from a model's validation <c>mAP50</c> score, used to display
/// a simple color-coded badge and plain-language summary in the Model Information dialog.
/// </summary>
public enum ModelQualityRating
{
    /// <summary>Top-tier clinical accuracy for the task.</summary>
    Excellent,

    /// <summary>Reliable everyday performance suitable for assisted clinical review.</summary>
    Strong,

    /// <summary>Useful baseline accuracy; manual verification recommended on subtle findings.</summary>
    Moderate,

    /// <summary>Early or limited model accuracy; treat predictions as rough suggestions only.</summary>
    Limited
}

/// <summary>
/// Manifest written by <c>sync-kaggle-models.ps1</c> into <c>wwwroot/models/models_metadata.json</c>
/// recording the Kaggle notebook slug, training version number, and UTC training/sync timestamps.
/// </summary>
public sealed record ModelsMetadataInfo
{
    /// <summary>Kaggle kernel identifier (e.g., <c>mathieuderbanne/dentalai</c>).</summary>
    [JsonPropertyName("kernel")]
    public string? Kernel { get; init; }

    /// <summary>Integer Kaggle notebook version number that produced these ONNX models.</summary>
    [JsonPropertyName("version")]
    public int? Version { get; init; }

    /// <summary>ISO-8601 UTC timestamp indicating when the model training run completed.</summary>
    [JsonPropertyName("trainedAtUtc")]
    public string? TrainedAtUtc { get; init; }

    /// <summary>ISO-8601 UTC timestamp indicating when the local build last synced from Kaggle.</summary>
    [JsonPropertyName("syncedAtUtc")]
    public string? SyncedAtUtc { get; init; }

    /// <summary>Filename of the synced FDI evaluation report JSON if present.</summary>
    [JsonPropertyName("fdiReportFile")]
    public string? FdiReportFile { get; init; }

    /// <summary>Filename of the synced dental pathology evaluation report JSON if present.</summary>
    [JsonPropertyName("diseaseReportFile")]
    public string? DiseaseReportFile { get; init; }

    /// <summary>Filename of the synced Tier 2 tooth-crop classifier evaluation report JSON if present.</summary>
    [JsonPropertyName("diseaseCropReportFile")]
    public string? DiseaseCropReportFile { get; init; }

    /// <summary>True when the Tier 2 <c>disease_crop_cls.onnx</c> model has been synced into <c>wwwroot/models/</c>.</summary>
    [JsonPropertyName("hasDiseaseCropModel")]
    public bool HasDiseaseCropModel { get; init; }
}

/// <summary>
/// Aggregate validation metrics (<c>mAP50</c>, <c>mAP50-95</c>, precision, recall) for either
/// bounding-box detection or instance-segmentation masks.
/// </summary>
public sealed record ModelMetricSummary
{
    /// <summary>Mean Average Precision at IoU 0.50 ("found the right object in the right spot").</summary>
    [JsonPropertyName("mAP50")]
    public double Map50 { get; init; }

    /// <summary>Strict Mean Average Precision averaged across IoU 0.50..0.95 (pixel-tight alignment).</summary>
    [JsonPropertyName("mAP50_95")]
    public double Map5095 { get; init; }

    /// <summary>Fraction of AI predictions that match a genuine ground-truth annotation.</summary>
    [JsonPropertyName("precision")]
    public double Precision { get; init; }

    /// <summary>Fraction of genuine ground-truth annotations successfully detected by the AI.</summary>
    [JsonPropertyName("recall")]
    public double Recall { get; init; }
}

/// <summary>
/// Optimal F1 score and corresponding confidence threshold for a single class (or macro summary).
/// Matches entries inside <c>optimal_conf_thresholds</c> produced by <c>dental_trainer.py</c>.
/// </summary>
public sealed record ClassThresholdInfo
{
    /// <summary>Peak F1 score achieved for this class on the validation set.</summary>
    [JsonPropertyName("best_f1")]
    public double? BestF1 { get; init; }

    /// <summary>Confidence threshold (`0..1`) that maximizes F1 for this class.</summary>
    [JsonPropertyName("best_conf")]
    public double? BestConf { get; init; }

    /// <summary>Macro-averaged peak F1 across all evaluated classes (populated on the <c>_macro</c> entry).</summary>
    [JsonPropertyName("mean_best_f1")]
    public double? MeanBestF1 { get; init; }

    /// <summary>Macro-averaged optimal confidence threshold (populated on the <c>_macro</c> entry).</summary>
    [JsonPropertyName("mean_best_conf")]
    public double? MeanBestConf { get; init; }
}

/// <summary>
/// Crop padding geometry recorded in <c>disease_crop_eval_report.json</c> so client-side
/// browser inference matches the exact training-time tooth crop framing (symmetric Tier 2 vs.
/// anatomically directional apical padding in Tier 2.5).
/// </summary>
public sealed record CropPaddingInfo
{
    /// <summary>Padding mode: <c>"directional_apical"</c> (Tier 2.5) or <c>"symmetric"</c> (Tier 2).</summary>
    [JsonPropertyName("mode")]
    public string? Mode { get; init; }

    /// <summary>Fractional horizontal padding added on both left and right tooth edges.</summary>
    [JsonPropertyName("pad_x")]
    public double? PadX { get; init; }

    /// <summary>Fractional symmetric vertical padding used when <see cref="Mode"/> is <c>"symmetric"</c>.</summary>
    [JsonPropertyName("pad_y")]
    public double? PadY { get; init; }

    /// <summary>Fractional root-apex padding (top for Q1/Q2 upper teeth, bottom for Q3/Q4 lower teeth).</summary>
    [JsonPropertyName("pad_apical")]
    public double? PadApical { get; init; }

    /// <summary>Fractional occlusal/crown padding opposite the root apex.</summary>
    [JsonPropertyName("pad_occlusal")]
    public double? PadOcclusal { get; init; }
}

/// <summary>
/// Deserialized representation of <c>fdi_eval_report.json</c> or <c>disease_eval_report.json</c>
/// produced by <c>dental_trainer.py</c>'s <c>evaluate_pipeline()</c>.
/// </summary>
public sealed record ModelEvalReport
{
    /// <summary>Pipeline key (<c>fdi</c>, <c>disease</c>, or <c>disease_crop</c>).</summary>
    [JsonPropertyName("pipeline")]
    public string? Pipeline { get; init; }

    /// <summary>Optional inference mode identifier (e.g., <c>"tooth_crop"</c> for the Tier 2 classifier).</summary>
    [JsonPropertyName("mode")]
    public string? Mode { get; init; }

    /// <summary>Optional CNN backbone name for Tier 2 models (e.g., <c>"efficientnet_b2"</c>).</summary>
    [JsonPropertyName("backbone")]
    public string? Backbone { get; init; }

    /// <summary>Number of individual tooth crops evaluated in validation (populated on Tier 2 crop reports).</summary>
    [JsonPropertyName("val_tooth_crops")]
    public int? ValToothCrops { get; init; }

    /// <summary>Optional crop padding geometry metadata matching Python <c>compute_tooth_crop_box</c>.</summary>
    [JsonPropertyName("crop_padding")]
    public CropPaddingInfo? CropPadding { get; init; }

    /// <summary>True when the Tier 3 tooth-crop classifier uses 9-dim FDI tooth-position conditioning.</summary>
    [JsonPropertyName("fdi_conditioned")]
    public bool FdiConditioned { get; init; }

    /// <summary>True when the exported ONNX model outputs exact spatial Grad-CAM lesion activation maps.</summary>
    [JsonPropertyName("has_gradcam")]
    public bool HasGradCam { get; init; }

    /// <summary>Path to the PyTorch <c>best.pt</c> checkpoint evaluated during training.</summary>
    [JsonPropertyName("weights")]
    public string? Weights { get; init; }

    /// <summary>Square input resolution in pixels used during evaluation and ONNX export (e.g., 640 or 1024).</summary>
    [JsonPropertyName("imgsz")]
    public int ImgSz { get; init; }

    /// <summary>ISO-8601 UTC timestamp recorded when evaluation completed (optional on older reports).</summary>
    [JsonPropertyName("trained_at_utc")]
    public string? TrainedAtUtc { get; init; }

    /// <summary>Bounding-box detection metrics across all classes.</summary>
    [JsonPropertyName("box")]
    public ModelMetricSummary? Box { get; init; }

    /// <summary>Instance-segmentation contour mask metrics across all classes.</summary>
    [JsonPropertyName("mask")]
    public ModelMetricSummary? Mask { get; init; }

    /// <summary>Per-class bounding-box AP50 keyed by FDI code (e.g., <c>"46"</c>) or pathology name.</summary>
    [JsonPropertyName("per_class_box_ap50")]
    public Dictionary<string, double>? PerClassBoxAp50 { get; init; }

    /// <summary>Per-class segmentation mask AP50 keyed by FDI code or pathology name.</summary>
    [JsonPropertyName("per_class_mask_ap50")]
    public Dictionary<string, double>? PerClassMaskAp50 { get; init; }

    /// <summary>Per-class optimal F1 confidence thresholds plus optional <c>"_macro"</c> summary.</summary>
    [JsonPropertyName("optimal_conf_thresholds")]
    public Dictionary<string, ClassThresholdInfo>? OptimalConfThresholds { get; init; }
}

/// <summary>
/// Single class accuracy entry prepared for UI display (such as a hardest-tooth chip or a
/// per-pathology accuracy row in the Model Information dialog).
/// </summary>
/// <param name="ClassKey">Canonical class identifier (FDI code like <c>"28"</c> or English pathology name).</param>
/// <param name="Ap50">Validation AP50 score in <c>[0, 1]</c>.</param>
/// <param name="OptimalConf">Optional optimal F1 confidence threshold in <c>[0, 1]</c>.</param>
public sealed record ClassPerformanceEntry(string ClassKey, double Ap50, double? OptimalConf);

/// <summary>
/// Single rendered Grad-CAM heatmap returned from <c>yoloInterop.classifyToothCropsFromCanvas</c>
/// for one triggered pathology on a tooth crop.
/// </summary>
/// <param name="ClassId">Pathology class index (`0..3`) matching <see cref="PathologyKind"/>.</param>
/// <param name="X1">Left edge of the heatmap box in native radiograph pixels.</param>
/// <param name="Y1">Top edge of the heatmap box in native radiograph pixels.</param>
/// <param name="X2">Right edge of the heatmap box in native radiograph pixels.</param>
/// <param name="Y2">Bottom edge of the heatmap box in native radiograph pixels.</param>
/// <param name="DataUrl">Semi-transparent thermal PNG data URL.</param>
public sealed record CropHeatmapResult(
    int ClassId,
    float X1,
    float Y1,
    float X2,
    float Y2,
    string DataUrl);

/// <summary>
/// Per-tooth multi-label pathology probabilities and optional Grad-CAM lesion heatmaps returned by
/// <c>yoloInterop.classifyToothCropsFromCanvas</c> for the Tier 2/3 tooth-crop classifier.
/// </summary>
/// <param name="Fdi">Two-digit FDI code of the classified tooth.</param>
/// <param name="Probabilities">Post-sigmoid probabilities ordered as <c>[Impacted, Caries, Periapical Lesion, Deep Caries]</c>.</param>
/// <param name="Heatmaps">Optional Grad-CAM lesion heatmaps rendered for triggered pathologies on this tooth.</param>
public sealed record ToothCropPrediction(
    string Fdi,
    float[] Probabilities,
    IReadOnlyList<CropHeatmapResult>? Heatmaps = null);

/// <summary>
/// Combined model version metadata and optional evaluation reports loaded from <c>wwwroot/models/</c>.
/// </summary>
/// <param name="Metadata">Parsed <c>models_metadata.json</c> manifest, or <c>null</c> if absent.</param>
/// <param name="FdiReport">Parsed <c>fdi_eval_report.json</c> report, or <c>null</c> if absent.</param>
/// <param name="DiseaseReport">Parsed <c>disease_eval_report.json</c> whole-image report, or <c>null</c> if absent.</param>
/// <param name="DiseaseCropReport">Parsed <c>disease_crop_eval_report.json</c> Tier 2 tooth-crop report, or <c>null</c> if absent.</param>
public sealed record ModelBundleInfo(
    ModelsMetadataInfo? Metadata,
    ModelEvalReport? FdiReport,
    ModelEvalReport? DiseaseReport,
    ModelEvalReport? DiseaseCropReport = null)
{
    /// <summary>Active pathology report preferred for display (Tier 2 tooth-crop report when available, else Tier 1 whole-image report).</summary>
    public ModelEvalReport? ActiveDiseaseReport => DiseaseCropReport ?? DiseaseReport;

    /// <summary>True when the Tier 2 native-resolution tooth-crop pathology classifier report is active.</summary>
    public bool UsesToothCropDiseaseReport => DiseaseCropReport is not null;

    /// <summary>True if at least one evaluation report (FDI, Disease, or Disease Crop) is available for display.</summary>
    public bool HasAnyReport => FdiReport is not null || DiseaseReport is not null || DiseaseCropReport is not null;

    /// <summary>True if either version metadata or any evaluation report is available.</summary>
    public bool HasAnyInfo => Metadata is not null || HasAnyReport;
}
