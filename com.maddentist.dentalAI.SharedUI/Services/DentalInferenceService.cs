using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed class DentalInferenceService(IJSRuntime js, ILocalizationService loc) : IDentalInferenceService
{
    private const string FdiModelKey = "fdi";
    private const string DiseaseModelKey = "disease";
    private const string FdiModelUrl = "models/teeth_fdi_seg.onnx";
    private const string DiseaseModelUrl = "models/disease_seg.onnx";

    private const int FdiInputSize = 640;
    private const int DiseaseInputSize = 1024; // Must match the imgsz used during ONNX export
    private const float ConfThreshold = 0.25f;
    private const float NmsIouThreshold = 0.45f;
    private const float MaskThreshold = 0.50f;
    private const float MergeMinIoU = 0.25f;

    private static readonly string[] FdiClasses =
    [
        "11", "12", "13", "14", "15", "16", "17", "18",
        "21", "22", "23", "24", "25", "26", "27", "28",
        "31", "32", "33", "34", "35", "36", "37", "38",
        "41", "42", "43", "44", "45", "46", "47", "48"
    ];

    private static readonly string[] DiseaseClasses =
        ["Impacted", "Caries", "Periapical Lesion", "Deep Caries"];

    public bool IsLoaded { get; private set; }

    public async Task EnsureModelsLoadedAsync(Func<string, Task>? onProgress = null)
    {
        if (IsLoaded) return;

        try
        {
            await ReportAsync(onProgress, loc["Progress_LoadingFdiTeethModel"]);
            await js.InvokeAsync<bool>("yoloInterop.loadModel", FdiModelKey, FdiModelUrl);

            await ReportAsync(onProgress, loc["Progress_LoadingPathologyModel"]);
            await js.InvokeAsync<bool>("yoloInterop.loadModel", DiseaseModelKey, DiseaseModelUrl);

            IsLoaded = true;
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException(loc.Format("Error_ErrorLoadingModels", ex.Message), ex);
        }
    }

    public async Task<ImageDimensions?> LoadRadiographToCanvasAsync(
        ElementReference fileInput,
        ElementReference canvas)
    {
        try
        {
            var dims = await js.InvokeAsync<ImageDimensions?>("yoloInterop.drawFileToCanvas", fileInput, canvas);
            return dims is { Width: > 0, Height: > 0 } ? dims : null;
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException(loc.Format("Error_ErrorLoadingRadiograph", ex.Message), ex);
        }
    }

    public async Task<ImageDimensions?> LoadRadiographBytesToCanvasAsync(
        byte[] bytes,
        string contentType,
        ElementReference canvas)
    {
        try
        {
            var dims = await js.InvokeAsync<ImageDimensions?>("yoloInterop.drawBytesToCanvas", canvas, bytes, contentType);
            return dims is { Width: > 0, Height: > 0 } ? dims : null;
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException(loc.Format("Error_ErrorLoadingRadiograph", ex.Message), ex);
        }
    }

    public async Task<IReadOnlyList<ToothResult>> AnalyzeRadiographAsync(
        ElementReference canvas,
        Func<string, Task>? onProgress = null)
    {
        if (!IsLoaded)
        {
            await EnsureModelsLoadedAsync(onProgress);
        }

        List<Detection> teeth;
        List<Detection> diseases;
        try
        {
            // 1. Detect all teeth with FDI numbers + polygon contours
            await ReportAsync(onProgress, loc["Progress_DetectingFdiTeeth"]);
            teeth = await js.InvokeAsync<List<Detection>>(
                "yoloInterop.detectAndSegmentFromCanvas",
                FdiModelKey, canvas, FdiInputSize, FdiClasses.Length,
                ConfThreshold, NmsIouThreshold, MaskThreshold
            );

            // 2. Detect pathologies + lesion contours
            await ReportAsync(onProgress, loc["Progress_DetectingPathologies"]);
            diseases = await js.InvokeAsync<List<Detection>>(
                "yoloInterop.detectAndSegmentFromCanvas",
                DiseaseModelKey, canvas, DiseaseInputSize, DiseaseClasses.Length,
                ConfThreshold, NmsIouThreshold, MaskThreshold
            );
        }
        catch (JSException ex)
        {
            throw new InvalidOperationException(loc.Format("Error_ErrorRunningAnalysis", ex.Message), ex);
        }

        // 3. Merge teeth and pathologies via IoU overlap
        await ReportAsync(onProgress, loc["Progress_BuildingDentalChart"]);
        return MergeTeethAndDiseases(teeth, diseases, MergeMinIoU);
    }

    private static Task ReportAsync(Func<string, Task>? onProgress, string message) =>
        onProgress is not null ? onProgress(message) : Task.CompletedTask;

    private static List<ToothResult> MergeTeethAndDiseases(
        List<Detection> teeth,
        List<Detection> diseases,
        float minIoU)
    {
        // Keep only the single highest-confidence detection per FDI number
        var bestToothByFdi = teeth
            .Where(t => t.ClassId >= 0 && t.ClassId < FdiClasses.Length)
            .GroupBy(t => t.ClassId)
            .ToDictionary(g => FdiClasses[g.Key], g => g.OrderByDescending(t => t.Score).First());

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

        return merged; // Already ordered 11..18, 21..28, 31..38, 41..48
    }

    private static float ComputeIoU(Detection a, Detection b)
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
