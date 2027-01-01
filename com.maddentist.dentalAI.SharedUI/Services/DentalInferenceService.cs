using System.Collections.Immutable;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Orchestrates DentalAI's dual-model ONNX instance-segmentation pipeline via JavaScript interop
/// (<c>yoloInterop.js</c>) and merges per-tooth FDI detections with dental pathology detections
/// using axis-aligned bounding-box Intersection-over-Union (IoU) overlap.
/// </summary>
/// <param name="js">Blazor JavaScript runtime used to drive ONNX Runtime Web and canvas operations.</param>
/// <param name="loc">Localization service used for progress status messages and user-facing error messages.</param>
public sealed class DentalInferenceService(IJSRuntime js, ILocalizationService loc) : IDentalInferenceService
{
    /// <summary>Session cache key in <c>yoloInterop.js</c> for the 32-class FDI tooth segmentation model.</summary>
    private const string FdiModelKey = "fdi";

    /// <summary>Session cache key in <c>yoloInterop.js</c> for the 4-class dental pathology segmentation model (Tier 1 fallback).</summary>
    private const string DiseaseModelKey = "disease";

    /// <summary>Session cache key in <c>yoloInterop.js</c> for the Tier 2 native-resolution tooth-crop pathology classifier.</summary>
    private const string DiseaseCropModelKey = "disease_crop";

    /// <summary>Relative URL of the static ONNX asset for FDI tooth numbering &amp; contours.</summary>
    private const string FdiModelUrl = "models/teeth_fdi_seg.onnx";

    /// <summary>Relative URL of the static ONNX asset for dental pathology segmentation (Tier 1 fallback).</summary>
    private const string DiseaseModelUrl = "models/disease_seg.onnx";

    /// <summary>Relative URL of the optional Tier 2 native-resolution tooth-crop pathology classifier.</summary>
    private const string DiseaseCropModelUrl = "models/disease_crop_cls.onnx";

    /// <summary>Relative URL of the Kaggle sync metadata manifest written by <c>sync-kaggle-models.ps1</c>.</summary>
    private const string ModelsMetadataUrl = "models/models_metadata.json";

    /// <summary>Relative URL of the FDI model evaluation report JSON produced by <c>dental_trainer.py</c>.</summary>
    private const string FdiEvalReportUrl = "models/fdi_eval_report.json";

    /// <summary>Relative URL of the pathology model evaluation report JSON produced by <c>dental_trainer.py</c>.</summary>
    private const string DiseaseEvalReportUrl = "models/disease_eval_report.json";

    /// <summary>Relative URL of the optional Tier 2 tooth-crop classifier evaluation report JSON.</summary>
    private const string DiseaseCropEvalReportUrl = "models/disease_crop_eval_report.json";

    /// <summary>Cached model metadata and evaluation reports loaded once per session.</summary>
    private ModelBundleInfo? _cachedModelInfo;

    /// <summary>True when the Tier 2 native-resolution tooth-crop classifier (<c>disease_crop_cls.onnx</c>) is loaded and active.</summary>
    private bool _usesToothCropClassifier;

    /// <summary>Default square input size expected by <c>teeth_fdi_seg.onnx</c> when <c>fdi_eval_report.json</c> omits <c>imgsz</c> (promoted from 640 to 1024 per Issue #6 ablation).</summary>
    private const int FdiInputSize = 1024;

    /// <summary>Fixed square input size expected by <c>disease_seg.onnx</c> (must match Kaggle export <c>imgsz=1024</c>).</summary>
    private const int DiseaseInputSize = 1024;

    /// <summary>Fixed square input size expected by Tier 2 <c>disease_crop_cls.onnx</c> (224x224 CLAHE crop).</summary>
    private const int DiseaseCropInputSize = 224;

    /// <summary>CLAHE contrast clip limit matching Python <c>TOOTH_CROP_CLAHE_CLIP</c>.</summary>
    private const float ToothCropClaheClip = 2.0f;

    /// <summary>Minimum class confidence required to keep a raw YOLO detection candidate.</summary>
    private const float ConfThreshold = 0.25f;

    /// <summary>IoU threshold applied during Non-Maximum Suppression to collapse overlapping predictions.</summary>
    private const float NmsIouThreshold = 0.45f;

    /// <summary>Sigmoid probability cutoff used to binarize decoded YOLO prototype segmentation masks.</summary>
    private const float MaskThreshold = 0.50f;

    /// <summary>Minimum IoU overlap between a tooth box and a pathology box to assign that pathology to the tooth.</summary>
    private const float MergeMinIoU = 0.25f;

    /// <summary>
    /// Ordered 32 permanent FDI tooth labels matching class indices <c>0..31</c> exported by <c>teeth_fdi_seg.onnx</c>.
    /// </summary>
    private static readonly ImmutableArray<string> FdiClasses = DentalTaxonomyConstants.FdiClasses;

    /// <summary>
    /// Neutral English pathology names matching class indices <c>0..3</c> exported by <c>disease_seg.onnx</c>
    /// and aligned 1:1 with <see cref="PathologyKind"/>.
    /// </summary>
    private static readonly ImmutableArray<string> DiseaseClasses = DentalTaxonomyConstants.DiseaseClasses;

    /// <inheritdoc />
    public bool IsLoaded { get; private set; }

    /// <inheritdoc />
    public async Task EnsureModelsLoadedAsync(Func<string, Task>? onProgress = null)
    {
        // Fast path: both ONNX sessions are already initialized in JS memory.
        if (IsLoaded) return;

        try
        {
            // Step 1: Load and compile the 32-class FDI tooth segmentation session.
            await ReportAsync(onProgress, loc["Progress_LoadingFdiTeethModel"]);
            await js.InvokeAsync<bool>("yoloInterop.loadModel", FdiModelKey, FdiModelUrl);

            // Step 2: Prefer Tier 2 tooth-crop pathology classifier when synced; otherwise load Tier 1 disease_seg.onnx.
            await ReportAsync(onProgress, loc["Progress_LoadingPathologyModel"]);
            _usesToothCropClassifier = await js.InvokeAsync<bool>(
                "yoloInterop.tryLoadModel", DiseaseCropModelKey, DiseaseCropModelUrl);

            if (!_usesToothCropClassifier)
            {
                await js.InvokeAsync<bool>("yoloInterop.loadModel", DiseaseModelKey, DiseaseModelUrl);
            }

            IsLoaded = true;
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(DentalInferenceService), "load_models", ex);
            throw new InvalidOperationException(loc.Format("Error_ErrorLoadingModels", ex.Message), ex);
        }
    }

    /// <inheritdoc />
    public async Task<ImageDimensions?> LoadRadiographToCanvasAsync(
        ElementReference fileInput,
        ElementReference canvas)
    {
        try
        {
            // JS reads the browser file input, hashes its bytes (SHA-256), and paints the bitmap onto the canvas.
            var dims = await js.InvokeAsync<ImageDimensions?>("yoloInterop.drawFileToCanvas", fileInput, canvas);
            return dims is { Width: > 0, Height: > 0 } ? dims : null;
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(DentalInferenceService), "load_radiograph_file", ex);
            throw new InvalidOperationException(loc.Format("Error_ErrorLoadingRadiograph", ex.Message), ex);
        }
    }

    /// <inheritdoc />
    public async Task<ImageDimensions?> LoadRadiographBytesToCanvasAsync(
        byte[] bytes,
        string contentType,
        ElementReference canvas)
    {
        try
        {
            // Transfers the raw image byte array to JS to decode via createImageBitmap and draw onto the canvas.
            var dims = await js.InvokeAsync<ImageDimensions?>("yoloInterop.drawBytesToCanvas", canvas, bytes, contentType);
            return dims is { Width: > 0, Height: > 0 } ? dims : null;
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(DentalInferenceService), "load_radiograph_bytes", ex);
            throw new InvalidOperationException(loc.Format("Error_ErrorLoadingRadiograph", ex.Message), ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ToothResult>> AnalyzeRadiographAsync(
        ElementReference canvas,
        Func<string, Task>? onProgress = null)
    {
        // Guard: ensure ONNX sessions are initialized even if caller skipped preloading.
        if (!IsLoaded)
        {
            await EnsureModelsLoadedAsync(onProgress);
        }

        List<Detection> teeth;
        List<Detection>? diseases = null;
        List<ToothCropPrediction>? cropPredictions = null;
        float[]? cropThresholds = null;
        try
        {
            // Resolve model metadata once so FDI input resolution follows fdi_eval_report.json
            // (stays compatible with 640px v15 exports while defaulting to 1024px per Issue #6).
            var modelInfo = await GetModelInfoAsync();
            var fdiInputSize = modelInfo.FdiReport is { ImgSz: >= 320 } fr ? fr.ImgSz : FdiInputSize;

            // Step 1: Run the 32-class FDI model (class-agnostic NMS ensures one physical tooth = one detection).
            await ReportAsync(onProgress, loc["Progress_DetectingFdiTeeth"]);
            teeth = await js.InvokeAsync<List<Detection>>(
                "yoloInterop.detectAndSegmentFromCanvas",
                FdiModelKey, canvas, fdiInputSize, FdiClasses.Length,
                ConfThreshold, NmsIouThreshold, MaskThreshold
            );

            if (_usesToothCropClassifier)
            {
                // Step 2 (Tier 2 / 2.5): Classify every detected tooth from its native-resolution CLAHE crop,
                // honoring crop resolution and directional apical padding metadata from disease_crop_eval_report.json.
                var cropSize = modelInfo.DiseaseCropReport is { ImgSz: >= 64 } cr ? cr.ImgSz : DiseaseCropInputSize;
                var (padX, padY, directionalApical, padApical, padOcclusal) =
                    ModelEvaluationInterpreter.ResolveCropPadding(modelInfo.DiseaseCropReport);
                cropThresholds = ModelEvaluationInterpreter.ResolvePerClassConfThresholds(
                    modelInfo.DiseaseCropReport,
                    DiseaseClasses,
                    ConfThreshold);

                var uniqueToothBoxes = DeduplicateTeethByFdi(teeth)
                    .Select(kv => new { fdi = kv.Key, x1 = kv.Value.X1, y1 = kv.Value.Y1, x2 = kv.Value.X2, y2 = kv.Value.Y2 })
                    .ToList();

                await ReportAsync(onProgress, loc["Progress_DetectingPathologies"]);
                cropPredictions = await js.InvokeAsync<List<ToothCropPrediction>>(
                    "yoloInterop.classifyToothCropsFromCanvas",
                    DiseaseCropModelKey, canvas, uniqueToothBoxes, cropSize,
                    padX, padY, ToothCropClaheClip, true,
                    directionalApical, padApical, padOcclusal, cropThresholds
                );
            }
            else
            {
                // Step 2 (Tier 1 fallback): Load synced per-pathology optimal F1 thresholds and run disease_seg.onnx.
                var diseaseConfThresholds = ModelEvaluationInterpreter.ResolvePerClassConfThresholds(
                    modelInfo.DiseaseReport,
                    DiseaseClasses,
                    ConfThreshold);

                var diseaseInputSize = modelInfo.DiseaseReport is { ImgSz: >= 320 } dr ? dr.ImgSz : DiseaseInputSize;
                await ReportAsync(onProgress, loc["Progress_DetectingPathologies"]);
                diseases = await js.InvokeAsync<List<Detection>>(
                    "yoloInterop.detectAndSegmentFromCanvas",
                    DiseaseModelKey, canvas, diseaseInputSize, DiseaseClasses.Length,
                    ConfThreshold, NmsIouThreshold, MaskThreshold, diseaseConfThresholds
                );
            }
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(DentalInferenceService), "analyze_radiograph", ex);
            throw new InvalidOperationException(loc.Format("Error_ErrorRunningAnalysis", ex.Message), ex);
        }

        // Step 3: Fuse FDI teeth and pathology results into a complete 32-tooth clinical odontogram.
        await ReportAsync(onProgress, loc["Progress_BuildingDentalChart"]);
        return _usesToothCropClassifier
            ? MergeTeethAndCropPredictions(teeth, cropPredictions ?? [], cropThresholds ?? [ConfThreshold, ConfThreshold, ConfThreshold, ConfThreshold])
            : MergeTeethAndDiseases(teeth, diseases ?? [], MergeMinIoU);
    }

    /// <summary>
    /// Safely invokes the optional UI progress callback if supplied.
    /// </summary>
    private static Task ReportAsync(Func<string, Task>? onProgress, string message) =>
        onProgress is not null ? onProgress(message) : Task.CompletedTask;

    /// <summary>
    /// Deduplicates raw FDI tooth detections and applies Tier 3 anatomical arch-consistency
    /// post-processing (distinct duplicate-FDI rescue and adjacent inversion repair).
    /// </summary>
    private static Dictionary<string, Detection> DeduplicateTeethByFdi(List<Detection> teeth) =>
        ToothArchCorrector.CorrectAndDeduplicate(teeth);

    /// <summary>
    /// Builds a deterministic 32-tooth chart from FDI detections and Tier 2 per-tooth pathology
    /// probabilities (<c>disease_crop_cls.onnx</c>), attaching every pathology whose probability
    /// meets or exceeds its class-specific confidence cutoff.
    /// </summary>
    /// <param name="teeth">Raw detections from <c>teeth_fdi_seg.onnx</c>.</param>
    /// <param name="cropPredictions">Per-tooth multi-label probability predictions from <c>disease_crop_cls.onnx</c>.</param>
    /// <param name="perClassThresholds">Ordered 4-element confidence cutoffs matching <see cref="DiseaseClasses"/>.</param>
    internal static List<ToothResult> MergeTeethAndCropPredictions(
        List<Detection> teeth,
        List<ToothCropPrediction> cropPredictions,
        float[] perClassThresholds)
    {
        var bestToothByFdi = DeduplicateTeethByFdi(teeth);
        var predsByFdi = cropPredictions
            .GroupBy(p => p.Fdi, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var merged = new List<ToothResult>(FdiClasses.Length);

        foreach (var fdi in FdiClasses)
        {
            if (!bestToothByFdi.TryGetValue(fdi, out var t))
            {
                merged.Add(new ToothResult(
                    Fdi: fdi,
                    Status: "Absent",
                    IsPresent: false,
                    IsSound: false,
                    ToothScore: 0f,
                    X1: 0f, Y1: 0f, X2: 0f, Y2: 0f,
                    Polygon: [],
                    Pathologies: []
                ));
                continue;
            }

            var pathologies = new List<ToothPathology>();
            if (predsByFdi.TryGetValue(fdi, out var pred) && pred.Probabilities is { } probs)
            {
                var heatmapsByClass = pred.Heatmaps?
                    .Where(h => !string.IsNullOrWhiteSpace(h.DataUrl) && h.X2 > h.X1 && h.Y2 > h.Y1)
                    .GroupBy(h => h.ClassId)
                    .ToDictionary(g => g.Key, g => g.First());

                int count = Math.Min(DiseaseClasses.Length, probs.Length);
                for (int c = 0; c < count; c++)
                {
                    float cutoff = c < perClassThresholds.Length ? perClassThresholds[c] : ConfThreshold;
                    if (probs[c] >= cutoff)
                    {
                        LesionHeatmap? heatmap = heatmapsByClass is not null
                            && heatmapsByClass.TryGetValue(c, out var hm)
                            ? new LesionHeatmap(hm.X1, hm.Y1, hm.X2, hm.Y2, hm.DataUrl)
                            : null;
                        pathologies.Add(new ToothPathology((PathologyKind)c, DiseaseClasses[c], probs[c], false, heatmap));
                    }
                }
                pathologies.Sort((a, b) => b.Score.CompareTo(a.Score));
            }

            bool isSound = pathologies.Count == 0;
            string status = isSound
                ? "Sound"
                : string.Join(", ", pathologies.Select(p => $"{p.Name} ({p.Score:P0})"));

            merged.Add(new ToothResult(
                Fdi: fdi,
                Status: status,
                IsPresent: true,
                IsSound: isSound,
                ToothScore: t.Score,
                X1: t.X1, Y1: t.Y1, X2: t.X2, Y2: t.Y2,
                Polygon: t.Polygon,
                Pathologies: pathologies
            ));
        }

        return merged;
    }

    /// <summary>
    /// Builds a deterministic 32-tooth chart by deduplicating FDI tooth predictions to the highest-confidence
    /// instance per FDI code and attaching any pathology detections whose bounding boxes overlap above
    /// <paramref name="minIoU"/>.
    /// </summary>
    /// <param name="teeth">Raw detections from <c>teeth_fdi_seg.onnx</c>.</param>
    /// <param name="diseases">Raw detections from <c>disease_seg.onnx</c>.</param>
    /// <param name="minIoU">Minimum bounding-box IoU required to associate a pathology with a tooth.</param>
    internal static List<ToothResult> MergeTeethAndDiseases(
        List<Detection> teeth,
        List<Detection> diseases,
        float minIoU)
    {
        // Step 1: Deduplicate tooth detections so each FDI number keeps only its single highest-confidence box.
        var bestToothByFdi = DeduplicateTeethByFdi(teeth);

        var merged = new List<ToothResult>(FdiClasses.Length);

        // Step 2: Emit one ToothResult for every permanent FDI slot (11..48), marking undetected slots Absent.
        foreach (var fdi in FdiClasses)
        {
            if (!bestToothByFdi.TryGetValue(fdi, out var t))
            {
                merged.Add(new ToothResult(
                    Fdi: fdi,
                    Status: "Absent",
                    IsPresent: false,
                    IsSound: false,
                    ToothScore: 0f,
                    X1: 0f, Y1: 0f, X2: 0f, Y2: 0f,
                    Polygon: [],
                    Pathologies: []
                ));
                continue;
            }

            // Step 3: Match all pathology boxes overlapping this tooth above minIoU, ordered highest confidence first.
            var pathologies = diseases
                .Where(d => d.ClassId >= 0 && d.ClassId < DiseaseClasses.Length && ComputeIoU(t, d) >= minIoU)
                .OrderByDescending(d => d.Score)
                .Select(d => new ToothPathology((PathologyKind)d.ClassId, DiseaseClasses[d.ClassId], d.Score))
                .ToList();

            bool isSound = pathologies.Count == 0;
            string status = isSound
                ? "Sound"
                : string.Join(", ", pathologies.Select(p => $"{p.Name} ({p.Score:P0})"));

            merged.Add(new ToothResult(
                Fdi: fdi,
                Status: status,
                IsPresent: true,
                IsSound: isSound,
                ToothScore: t.Score,
                X1: t.X1, Y1: t.Y1, X2: t.X2, Y2: t.Y2,
                Polygon: t.Polygon,
                Pathologies: pathologies
            ));
        }

        // Result is guaranteed to stay in canonical FDI order: 11..18, 21..28, 31..38, 41..48.
        return merged;
    }

    /// <inheritdoc />
    public async Task<ModelBundleInfo> GetModelInfoAsync()
    {
        if (_cachedModelInfo is not null)
        {
            return _cachedModelInfo;
        }

        try
        {
            // Fetch all optional JSON assets concurrently via JS fetch (works in both WebUI and WinUI).
            var metaTask = js.InvokeAsync<string?>("yoloInterop.fetchTextOrNull", ModelsMetadataUrl).AsTask();
            var fdiTask = js.InvokeAsync<string?>("yoloInterop.fetchTextOrNull", FdiEvalReportUrl).AsTask();
            var diseaseTask = js.InvokeAsync<string?>("yoloInterop.fetchTextOrNull", DiseaseEvalReportUrl).AsTask();
            var diseaseCropTask = js.InvokeAsync<string?>("yoloInterop.fetchTextOrNull", DiseaseCropEvalReportUrl).AsTask();

            await Task.WhenAll(metaTask, fdiTask, diseaseTask, diseaseCropTask);

            var metadata = ModelEvaluationInterpreter.ParseMetadataJson(metaTask.Result);
            var fdiReport = ModelEvaluationInterpreter.ParseEvalReportJson(fdiTask.Result);
            var diseaseReport = ModelEvaluationInterpreter.ParseEvalReportJson(diseaseTask.Result);
            var diseaseCropReport = ModelEvaluationInterpreter.ParseEvalReportJson(diseaseCropTask.Result);

            _cachedModelInfo = new ModelBundleInfo(metadata, fdiReport, diseaseReport, diseaseCropReport);
            return _cachedModelInfo;
        }
        catch (JSException)
        {
            return new ModelBundleInfo(null, null, null);
        }
    }

    /// <summary>
    /// Computes the axis-aligned bounding-box Intersection-over-Union (IoU) ratio in <c>[0..1]</c>
    /// between two detections.
    /// </summary>
    internal static float ComputeIoU(Detection a, Detection b)
    {
        float ix1 = Math.Max(a.X1, b.X1);
        float iy1 = Math.Max(a.Y1, b.Y1);
        float ix2 = Math.Min(a.X2, b.X2);
        float iy2 = Math.Min(a.Y2, b.Y2);

        float inter = Math.Max(0, ix2 - ix1) * Math.Max(0, iy2 - iy1);
        float areaA = (a.X2 - a.X1) * (a.Y2 - a.Y1);
        float areaB = (b.X2 - b.X1) * (b.Y2 - b.Y1);
        float union = areaA + areaB - inter;
        return union > 0 ? inter / union : 0;
    }
}
