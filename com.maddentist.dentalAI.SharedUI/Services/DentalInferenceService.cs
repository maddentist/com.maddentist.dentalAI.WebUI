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

    /// <summary>Session cache key in <c>yoloInterop.js</c> for the 4-class dental pathology segmentation model.</summary>
    private const string DiseaseModelKey = "disease";

    /// <summary>Relative URL of the static ONNX asset for FDI tooth numbering &amp; contours.</summary>
    private const string FdiModelUrl = "models/teeth_fdi_seg.onnx";

    /// <summary>Relative URL of the static ONNX asset for dental pathology segmentation.</summary>
    private const string DiseaseModelUrl = "models/disease_seg.onnx";

    /// <summary>Relative URL of the Kaggle sync metadata manifest written by <c>sync-kaggle-models.ps1</c>.</summary>
    private const string ModelsMetadataUrl = "models/models_metadata.json";

    /// <summary>Relative URL of the FDI model evaluation report JSON produced by <c>dental_trainer.py</c>.</summary>
    private const string FdiEvalReportUrl = "models/fdi_eval_report.json";

    /// <summary>Relative URL of the pathology model evaluation report JSON produced by <c>dental_trainer.py</c>.</summary>
    private const string DiseaseEvalReportUrl = "models/disease_eval_report.json";

    /// <summary>Cached model metadata and evaluation reports loaded once per session.</summary>
    private ModelBundleInfo? _cachedModelInfo;

    /// <summary>Fixed square input size expected by <c>teeth_fdi_seg.onnx</c> (must match Kaggle export <c>imgsz=640</c>).</summary>
    private const int FdiInputSize = 640;

    /// <summary>Fixed square input size expected by <c>disease_seg.onnx</c> (must match Kaggle export <c>imgsz=1024</c>).</summary>
    private const int DiseaseInputSize = 1024;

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
    private static readonly string[] FdiClasses =
    [
        "11", "12", "13", "14", "15", "16", "17", "18",
        "21", "22", "23", "24", "25", "26", "27", "28",
        "31", "32", "33", "34", "35", "36", "37", "38",
        "41", "42", "43", "44", "45", "46", "47", "48"
    ];

    /// <summary>
    /// Neutral English pathology names matching class indices <c>0..3</c> exported by <c>disease_seg.onnx</c>
    /// and aligned 1:1 with <see cref="PathologyKind"/>.
    /// </summary>
    private static readonly string[] DiseaseClasses =
        ["Impacted", "Caries", "Periapical Lesion", "Deep Caries"];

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

            // Step 2: Load and compile the 4-class dental pathology segmentation session.
            await ReportAsync(onProgress, loc["Progress_LoadingPathologyModel"]);
            await js.InvokeAsync<bool>("yoloInterop.loadModel", DiseaseModelKey, DiseaseModelUrl);

            IsLoaded = true;
        }
        catch (JSException ex)
        {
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
        List<Detection> diseases;
        try
        {
            // Step 1: Run the 32-class FDI model (class-agnostic NMS ensures one physical tooth = one detection).
            await ReportAsync(onProgress, loc["Progress_DetectingFdiTeeth"]);
            teeth = await js.InvokeAsync<List<Detection>>(
                "yoloInterop.detectAndSegmentFromCanvas",
                FdiModelKey, canvas, FdiInputSize, FdiClasses.Length,
                ConfThreshold, NmsIouThreshold, MaskThreshold
            );

            // Step 2: Load synced per-pathology optimal F1 thresholds (falling back cleanly to ConfThreshold)
            // and run the higher-resolution 4-class pathology model (class-aware multi-label NMS).
            var modelInfo = await GetModelInfoAsync();
            var diseaseConfThresholds = ModelEvaluationInterpreter.ResolvePerClassConfThresholds(
                modelInfo.DiseaseReport,
                DiseaseClasses,
                ConfThreshold);

            await ReportAsync(onProgress, loc["Progress_DetectingPathologies"]);
            diseases = await js.InvokeAsync<List<Detection>>(
                "yoloInterop.detectAndSegmentFromCanvas",
                DiseaseModelKey, canvas, DiseaseInputSize, DiseaseClasses.Length,
                ConfThreshold, NmsIouThreshold, MaskThreshold, diseaseConfThresholds
            );
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException(loc.Format("Error_ErrorRunningAnalysis", ex.Message), ex);
        }

        // Step 3: Fuse FDI teeth and pathology detections into a complete 32-tooth clinical odontogram.
        await ReportAsync(onProgress, loc["Progress_BuildingDentalChart"]);
        return MergeTeethAndDiseases(teeth, diseases, MergeMinIoU);
    }

    /// <summary>
    /// Safely invokes the optional UI progress callback if supplied.
    /// </summary>
    private static Task ReportAsync(Func<string, Task>? onProgress, string message) =>
        onProgress is not null ? onProgress(message) : Task.CompletedTask;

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
        var bestToothByFdi = teeth
            .Where(t => t.ClassId >= 0 && t.ClassId < FdiClasses.Length)
            .GroupBy(t => t.ClassId)
            .ToDictionary(g => FdiClasses[g.Key], g => g.OrderByDescending(t => t.Score).First());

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
            // Fetch all three optional JSON assets concurrently via JS fetch (works in both WebUI and WinUI).
            var metaTask = js.InvokeAsync<string?>("yoloInterop.fetchTextOrNull", ModelsMetadataUrl).AsTask();
            var fdiTask = js.InvokeAsync<string?>("yoloInterop.fetchTextOrNull", FdiEvalReportUrl).AsTask();
            var diseaseTask = js.InvokeAsync<string?>("yoloInterop.fetchTextOrNull", DiseaseEvalReportUrl).AsTask();

            await Task.WhenAll(metaTask, fdiTask, diseaseTask);

            var metadata = ModelEvaluationInterpreter.ParseMetadataJson(metaTask.Result);
            var fdiReport = ModelEvaluationInterpreter.ParseEvalReportJson(fdiTask.Result);
            var diseaseReport = ModelEvaluationInterpreter.ParseEvalReportJson(diseaseTask.Result);

            _cachedModelInfo = new ModelBundleInfo(metadata, fdiReport, diseaseReport);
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
