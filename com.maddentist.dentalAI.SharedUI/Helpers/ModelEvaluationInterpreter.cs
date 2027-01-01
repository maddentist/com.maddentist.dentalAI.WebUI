using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Pure helper translating raw YOLO11-seg evaluation reports (<c>fdi_eval_report.json</c>,
/// <c>disease_eval_report.json</c>) and Kaggle sync metadata (<c>models_metadata.json</c>)
/// into clinically intuitive scores, quality tiers, and plain-language highlights.
/// </summary>
public static class ModelEvaluationInterpreter
{
    /// <summary>Canonical display order for the 4 DENTEX dental pathology classes.</summary>
    private static readonly ImmutableArray<string> CanonicalPathologies = DentalTaxonomyConstants.DiseaseClasses;

    /// <summary>Shared case-insensitive JSON serializer options for parsing synced model JSON files.</summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Safely deserializes <c>models_metadata.json</c>, returning <c>null</c> on empty or malformed input.
    /// </summary>
    /// <param name="json">Raw JSON text fetched from <c>models/models_metadata.json</c>.</param>
    /// <returns>Parsed <see cref="ModelsMetadataInfo"/> or <c>null</c>.</returns>
    public static ModelsMetadataInfo? ParseMetadataJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<ModelsMetadataInfo>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Safely deserializes <c>fdi_eval_report.json</c> or <c>disease_eval_report.json</c>,
    /// returning <c>null</c> on empty or malformed input.
    /// </summary>
    /// <param name="json">Raw JSON text fetched from <c>models/*_eval_report.json</c>.</param>
    /// <returns>Parsed <see cref="ModelEvalReport"/> or <c>null</c>.</returns>
    public static ModelEvalReport? ParseEvalReportJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var report = JsonSerializer.Deserialize<ModelEvalReport>(json, JsonOptions);
            return report is { Box: not null } || report is { Mask: not null } ? report : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves the newest valid UTC training timestamp across the evaluation reports and manifest metadata.
    /// </summary>
    /// <param name="metadata">Optional synced Kaggle manifest.</param>
    /// <param name="fdiReport">Optional FDI evaluation report.</param>
    /// <param name="diseaseReport">Optional pathology evaluation report.</param>
    /// <returns>Newest parsed <see cref="DateTimeOffset"/> in UTC, or <c>null</c> when unavailable.</returns>
    public static DateTimeOffset? ResolveTrainingDateUtc(
        ModelsMetadataInfo? metadata,
        ModelEvalReport? fdiReport,
        ModelEvalReport? diseaseReport,
        ModelEvalReport? diseaseCropReport = null)
    {
        DateTimeOffset? latest = null;
        string?[] candidates =
            [fdiReport?.TrainedAtUtc, diseaseReport?.TrainedAtUtc, diseaseCropReport?.TrainedAtUtc, metadata?.TrainedAtUtc];

        foreach (var raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
            {
                if (latest is null || parsed > latest.Value)
                {
                    latest = parsed;
                }
            }
        }

        return latest;
    }

    /// <summary>
    /// Maps a validation <c>mAP50</c> score (<c>0..1</c>) to a human-friendly clinical quality tier.
    /// Uses domain-calibrated thresholds because full-arch tooth enumeration routinely exceeds 90%,
    /// whereas panoramic pathology detection on DENTEX peaks around ~55-75% even on top benchmarks.
    /// </summary>
    /// <param name="map50">Validation <c>mAP50</c> score in <c>[0, 1]</c>.</param>
    /// <param name="isPathology">True for the 4-class dental pathology model; false for the 32-class FDI model.</param>
    /// <returns>Calibrated <see cref="ModelQualityRating"/> tier.</returns>
    public static ModelQualityRating RateMap50(double map50, bool isPathology)
    {
        var clamped = Math.Clamp(map50, 0.0, 1.0);
        if (isPathology)
        {
            return clamped switch
            {
                >= 0.72 => ModelQualityRating.Excellent,
                >= 0.52 => ModelQualityRating.Strong,
                >= 0.35 => ModelQualityRating.Moderate,
                _ => ModelQualityRating.Limited
            };
        }

        return clamped switch
        {
            >= 0.95 => ModelQualityRating.Excellent,
            >= 0.88 => ModelQualityRating.Strong,
            >= 0.75 => ModelQualityRating.Moderate,
            _ => ModelQualityRating.Limited
        };
    }

    /// <summary>
    /// Translates an FDI recall ratio (<c>0..1</c>) into the expected number of teeth detected on a
    /// typical adult panoramic radiograph containing 28 permanent teeth.
    /// </summary>
    /// <param name="recall">Validation recall in <c>[0, 1]</c>.</param>
    /// <returns>Rounded integer between <c>0</c> and <c>28</c>.</returns>
    public static int EstimateTeethFoundOutOf28(double recall) =>
        (int)Math.Round(Math.Clamp(recall, 0.0, 1.0) * 28.0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Translates a precision or recall ratio (<c>0..1</c>) into an intuitive whole number out of 100
    /// (e.g., <c>0.968</c> -> <c>97</c> for "out of 100 labeled teeth, ~97 are right").
    /// </summary>
    /// <param name="ratio">Metric value in <c>[0, 1]</c>.</param>
    /// <returns>Rounded integer between <c>0</c> and <c>100</c>.</returns>
    public static int EstimateOutOf100(double ratio) =>
        (int)Math.Round(Math.Clamp(ratio, 0.0, 1.0) * 100.0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Extracts the macro-averaged optimal F1 confidence threshold from a report, preferring the
    /// explicit <c>_macro</c> summary entry and falling back to averaging individual class thresholds.
    /// </summary>
    /// <param name="report">Evaluation report containing <see cref="ModelEvalReport.OptimalConfThresholds"/>.</param>
    /// <returns>Optimal confidence threshold in <c>[0, 1]</c>, or <c>null</c> when unavailable.</returns>
    public static double? GetMacroOptimalConfidence(ModelEvalReport? report)
    {
        var thresholds = report?.OptimalConfThresholds;
        if (thresholds is null || thresholds.Count == 0) return null;

        if (thresholds.TryGetValue("_macro", out var macro) && macro.MeanBestConf.HasValue)
        {
            return Math.Clamp(macro.MeanBestConf.Value, 0.0, 1.0);
        }

        var perClassConfs = thresholds
            .Where(kv => !string.Equals(kv.Key, "_macro", StringComparison.Ordinal) && kv.Value.BestConf.HasValue)
            .Select(kv => kv.Value.BestConf!.Value)
            .ToList();

        return perClassConfs.Count > 0 ? Math.Clamp(perClassConfs.Average(), 0.0, 1.0) : null;
    }

    /// <summary>
    /// Extracts the macro-averaged peak F1 score from a report when available.
    /// </summary>
    /// <param name="report">Evaluation report containing <see cref="ModelEvalReport.OptimalConfThresholds"/>.</param>
    /// <returns>Macro peak F1 score in <c>[0, 1]</c>, or <c>null</c> when unavailable.</returns>
    public static double? GetMacroBestF1(ModelEvalReport? report)
    {
        var thresholds = report?.OptimalConfThresholds;
        if (thresholds is null || thresholds.Count == 0) return null;

        if (thresholds.TryGetValue("_macro", out var macro) && macro.MeanBestF1.HasValue)
        {
            return Math.Clamp(macro.MeanBestF1.Value, 0.0, 1.0);
        }

        var perClassF1 = thresholds
            .Where(kv => !string.Equals(kv.Key, "_macro", StringComparison.Ordinal) && kv.Value.BestF1.HasValue)
            .Select(kv => kv.Value.BestF1!.Value)
            .ToList();

        return perClassF1.Count > 0 ? Math.Clamp(perClassF1.Average(), 0.0, 1.0) : null;
    }

    /// <summary>
    /// Returns the lowest-scoring classes in <paramref name="report"/> (ordered ascending by AP50)
    /// so clinicians can quickly see which teeth or pathologies require extra attention.
    /// </summary>
    /// <param name="report">Evaluation report to inspect.</param>
    /// <param name="useMaskScores">True to rank by segmentation mask AP50; false to rank by bounding-box AP50.</param>
    /// <param name="maxCount">Maximum number of weakest classes to return.</param>
    /// <returns>Ordered list of lowest-AP50 classes with optional per-class confidence thresholds.</returns>
    public static IReadOnlyList<ClassPerformanceEntry> GetWeakestClasses(
        ModelEvalReport? report,
        bool useMaskScores = false,
        int maxCount = 4)
    {
        if (report is null || maxCount <= 0) return [];

        var scores = useMaskScores
            ? (report.PerClassMaskAp50 is { Count: > 0 } ? report.PerClassMaskAp50 : report.PerClassBoxAp50)
            : (report.PerClassBoxAp50 is { Count: > 0 } ? report.PerClassBoxAp50 : report.PerClassMaskAp50);

        if (scores is null || scores.Count == 0) return [];

        var thresholds = report.OptimalConfThresholds;

        return scores
            .OrderBy(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(maxCount)
            .Select(kv => new ClassPerformanceEntry(
                kv.Key,
                Math.Clamp(kv.Value, 0.0, 1.0),
                thresholds is not null && thresholds.TryGetValue(kv.Key, out var t) ? t.BestConf : null))
            .ToList();
    }

    /// <summary>Default minimum allowed per-class confidence threshold after safety clamping.</summary>
    public const float MinSafeConfThreshold = 0.10f;

    /// <summary>Default maximum allowed per-class confidence threshold after safety clamping.</summary>
    public const float MaxSafeConfThreshold = 0.90f;

    /// <summary>
    /// Resolves an ordered per-class confidence threshold array matching <paramref name="classNames"/>
    /// from an evaluation report's <see cref="ModelEvalReport.OptimalConfThresholds"/>.
    /// Each threshold is clamped to [<paramref name="minThreshold"/>, <paramref name="maxThreshold"/>]
    /// so noisy validation curves can never disable a class or flood the chart with false positives.
    /// Missing reports or classes fall back cleanly to <paramref name="defaultThreshold"/>.
    /// </summary>
    /// <param name="report">Optional evaluation report (e.g., <c>disease_eval_report.json</c>).</param>
    /// <param name="classNames">Ordered class names aligned with model output class indices <c>0..N-1</c>.</param>
    /// <param name="defaultThreshold">Fallback confidence threshold used when a class has no valid entry.</param>
    /// <param name="minThreshold">Inclusive lower safety clamp.</param>
    /// <param name="maxThreshold">Inclusive upper safety clamp.</param>
    /// <returns>Float array of length <c>classNames.Count</c> ready to pass into <c>yoloInterop.detectAndSegmentFromCanvas</c>.</returns>
    public static float[] ResolvePerClassConfThresholds(
        ModelEvalReport? report,
        IReadOnlyList<string> classNames,
        float defaultThreshold = 0.25f,
        float minThreshold = MinSafeConfThreshold,
        float maxThreshold = MaxSafeConfThreshold)
    {
        ArgumentNullException.ThrowIfNull(classNames);

        var safeDefault = Math.Clamp(defaultThreshold, minThreshold, maxThreshold);
        var resolved = new float[classNames.Count];
        var thresholds = report?.OptimalConfThresholds;

        for (int i = 0; i < classNames.Count; i++)
        {
            if (thresholds is not null
                && thresholds.TryGetValue(classNames[i], out var entry)
                && entry.BestConf is double rawConf
                && double.IsFinite(rawConf))
            {
                resolved[i] = Math.Clamp((float)rawConf, minThreshold, maxThreshold);
            }
            else
            {
                resolved[i] = safeDefault;
            }
        }

        return resolved;
    }

    /// <summary>
    /// Resolves the exact tooth-crop padding geometry from <paramref name="cropReport"/> so browser
    /// inference automatically uses Tier 2.5 directional apical padding when present and stays 100%
    /// backwards-compatible with Tier 2 symmetric-padding reports.
    /// </summary>
    /// <param name="cropReport">Optional Tier 2 / Tier 2.5 evaluation report.</param>
    /// <returns>
    /// Tuple <c>(PadX, PadY, DirectionalApical, PadApical, PadOcclusal)</c> ready to pass into
    /// <c>yoloInterop.classifyToothCropsFromCanvas</c>.
    /// </returns>
    public static (float PadX, float PadY, bool DirectionalApical, float PadApical, float PadOcclusal)
        ResolveCropPadding(ModelEvalReport? cropReport)
    {
        var pad = cropReport?.CropPadding;
        if (pad is null)
        {
            return (0.25f, 0.30f, false, 0.50f, 0.15f);
        }

        bool directional = string.Equals(pad.Mode, "directional_apical", StringComparison.OrdinalIgnoreCase);
        float padX = pad.PadX is double px && double.IsFinite(px) ? Math.Clamp((float)px, 0f, 1f) : 0.25f;
        float padY = pad.PadY is double py && double.IsFinite(py) ? Math.Clamp((float)py, 0f, 1f) : 0.30f;
        float padApical = pad.PadApical is double pa && double.IsFinite(pa) ? Math.Clamp((float)pa, 0f, 1.5f) : 0.50f;
        float padOcclusal = pad.PadOcclusal is double po && double.IsFinite(po) ? Math.Clamp((float)po, 0f, 1f) : 0.15f;

        return (padX, padY, directional, padApical, padOcclusal);
    }

    /// <summary>
    /// Returns all pathology classes present in a disease evaluation report in canonical clinical order
    /// (<c>Impacted</c>, <c>Caries</c>, <c>Periapical Lesion</c>, <c>Deep Caries</c>).
    /// </summary>
    /// <param name="diseaseReport">Pathology evaluation report.</param>
    /// <returns>Ordered list of per-pathology AP50 and optimal confidence entries.</returns>
    public static IReadOnlyList<ClassPerformanceEntry> GetOrderedPathologyScores(ModelEvalReport? diseaseReport)
    {
        if (diseaseReport is null) return [];

        var scores = diseaseReport.PerClassBoxAp50 is { Count: > 0 }
            ? diseaseReport.PerClassBoxAp50
            : diseaseReport.PerClassMaskAp50;

        if (scores is null || scores.Count == 0) return [];

        var thresholds = diseaseReport.OptimalConfThresholds;
        var result = new List<ClassPerformanceEntry>(scores.Count);

        // Step 1: Add known DENTEX pathology classes in canonical clinical order.
        foreach (var name in CanonicalPathologies)
        {
            if (scores.TryGetValue(name, out var ap50))
            {
                result.Add(new ClassPerformanceEntry(
                    name,
                    Math.Clamp(ap50, 0.0, 1.0),
                    thresholds is not null && thresholds.TryGetValue(name, out var t) ? t.BestConf : null));
            }
        }

        // Step 2: Append any extra pathology keys that might be added in future dataset revisions.
        foreach (var kv in scores.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (CanonicalPathologies.Contains(kv.Key, StringComparer.Ordinal)) continue;
            result.Add(new ClassPerformanceEntry(
                kv.Key,
                Math.Clamp(kv.Value, 0.0, 1.0),
                thresholds is not null && thresholds.TryGetValue(kv.Key, out var t) ? t.BestConf : null));
        }

        return result;
    }
}
