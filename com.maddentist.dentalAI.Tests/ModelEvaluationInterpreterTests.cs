using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for <see cref="ModelEvaluationInterpreter"/> verifying JSON parsing,
/// clinical quality tiering, plain-language ratio conversions, weakest-class extraction,
/// optimal confidence aggregation, and UTC training date resolution.
/// </summary>
public sealed class ModelEvaluationInterpreterTests
{
    /// <summary>Verifies valid and malformed <c>models_metadata.json</c> deserialization.</summary>
    [Fact]
    public void ParseMetadataJson_HandlesValidAndMalformedInput()
    {
        const string json = """
        {
          "kernel": "mathieuderbanne/dentalai",
          "version": 12,
          "trainedAtUtc": "2026-12-30T22:10:59Z",
          "syncedAtUtc": "2026-12-30T23:00:00Z",
          "fdiReportFile": "fdi_eval_report.json",
          "diseaseReportFile": "disease_eval_report.json"
        }
        """;

        var meta = ModelEvaluationInterpreter.ParseMetadataJson(json);

        Assert.NotNull(meta);
        Assert.Equal("mathieuderbanne/dentalai", meta.Kernel);
        Assert.Equal(12, meta.Version);
        Assert.Equal("2026-12-30T22:10:59Z", meta.TrainedAtUtc);
        Assert.Null(ModelEvaluationInterpreter.ParseMetadataJson(null));
        Assert.Null(ModelEvaluationInterpreter.ParseMetadataJson("not-json"));
    }

    /// <summary>Verifies parsing of a realistic <c>fdi_eval_report.json</c> payload from <c>dental_trainer.py</c>.</summary>
    [Fact]
    public void ParseEvalReportJson_ParsesMetricsPerClassScoresAndThresholds()
    {
        const string json = """
        {
          "pipeline": "fdi",
          "imgsz": 640,
          "trained_at_utc": "2026-12-30T22:15:00+00:00",
          "box": { "mAP50": 0.9817, "mAP50_95": 0.5545, "precision": 0.9681, "recall": 0.9671 },
          "mask": { "mAP50": 0.9744, "mAP50_95": 0.4887, "precision": 0.9616, "recall": 0.9631 },
          "per_class_box_ap50": { "11": 0.9984, "28": 0.9315, "41": 0.9852 },
          "per_class_mask_ap50": { "11": 0.9879, "28": 0.9503, "41": 0.9181 },
          "optimal_conf_thresholds": {
            "11": { "best_f1": 0.9921, "best_conf": 0.4605 },
            "_macro": { "mean_best_f1": 0.9731, "mean_best_conf": 0.3173 }
          }
        }
        """;

        var report = ModelEvaluationInterpreter.ParseEvalReportJson(json);

        Assert.NotNull(report);
        Assert.Equal("fdi", report.Pipeline);
        Assert.Equal(640, report.ImgSz);
        Assert.NotNull(report.Box);
        Assert.Equal(0.9817, report.Box.Map50, 4);
        Assert.NotNull(report.Mask);
        Assert.Equal(0.9744, report.Mask.Map50, 4);
        Assert.Equal(0.3173, ModelEvaluationInterpreter.GetMacroOptimalConfidence(report)!.Value, 4);
        Assert.Equal(0.9731, ModelEvaluationInterpreter.GetMacroBestF1(report)!.Value, 4);

        // Weakest mask classes should put tooth "41" (0.9181) first.
        var weakestMask = ModelEvaluationInterpreter.GetWeakestClasses(report, useMaskScores: true, maxCount: 2);
        Assert.Equal(2, weakestMask.Count);
        Assert.Equal("41", weakestMask[0].ClassKey);
        Assert.Equal("28", weakestMask[1].ClassKey);

        Assert.Null(ModelEvaluationInterpreter.ParseEvalReportJson("{}"));
        Assert.Null(ModelEvaluationInterpreter.ParseEvalReportJson("bad-json"));
    }

    /// <summary>Verifies domain-calibrated quality tiers for FDI vs. dental pathology models.</summary>
    [Theory]
    [InlineData(0.98, false, ModelQualityRating.Excellent)]
    [InlineData(0.91, false, ModelQualityRating.Strong)]
    [InlineData(0.80, false, ModelQualityRating.Moderate)]
    [InlineData(0.60, false, ModelQualityRating.Limited)]
    [InlineData(0.76, true, ModelQualityRating.Excellent)]
    [InlineData(0.55, true, ModelQualityRating.Strong)]
    [InlineData(0.42, true, ModelQualityRating.Moderate)]
    [InlineData(0.20, true, ModelQualityRating.Limited)]
    public void RateMap50_ReturnsExpectedClinicalTier(double map50, bool isPathology, ModelQualityRating expected)
    {
        Assert.Equal(expected, ModelEvaluationInterpreter.RateMap50(map50, isPathology));
    }

    /// <summary>Verifies plain-language count conversions (out of 28 teeth and out of 100 predictions).</summary>
    [Fact]
    public void PlainLanguageRatioHelpers_RoundAndClampCleanly()
    {
        Assert.Equal(27, ModelEvaluationInterpreter.EstimateTeethFoundOutOf28(0.9671));
        Assert.Equal(28, ModelEvaluationInterpreter.EstimateTeethFoundOutOf28(1.2));
        Assert.Equal(0, ModelEvaluationInterpreter.EstimateTeethFoundOutOf28(-0.1));

        Assert.Equal(97, ModelEvaluationInterpreter.EstimateOutOf100(0.9681));
        Assert.Equal(100, ModelEvaluationInterpreter.EstimateOutOf100(1.5));
        Assert.Equal(0, ModelEvaluationInterpreter.EstimateOutOf100(-0.5));
    }

    /// <summary>Verifies canonical pathology ordering and fallback macro confidence averaging.</summary>
    [Fact]
    public void GetOrderedPathologyScores_UsesCanonicalOrderAndComputesFallbackMacroConf()
    {
        var report = new ModelEvalReport
        {
            Pipeline = "disease",
            Box = new ModelMetricSummary { Map50 = 0.58, Precision = 0.65, Recall = 0.54 },
            PerClassBoxAp50 = new Dictionary<string, double>
            {
                ["Deep Caries"] = 0.62,
                ["Caries"] = 0.45,
                ["Impacted"] = 0.81,
                ["Periapical Lesion"] = 0.44
            },
            OptimalConfThresholds = new Dictionary<string, ClassThresholdInfo>
            {
                ["Impacted"] = new() { BestF1 = 0.80, BestConf = 0.40 },
                ["Caries"] = new() { BestF1 = 0.50, BestConf = 0.20 }
            }
        };

        var ordered = ModelEvaluationInterpreter.GetOrderedPathologyScores(report);

        Assert.Equal(["Impacted", "Caries", "Periapical Lesion", "Deep Caries"], ordered.Select(x => x.ClassKey));
        Assert.Equal(0.40, ordered[0].OptimalConf!.Value, 4);
        Assert.Null(ordered[2].OptimalConf);
        // Without explicit _macro entry, falls back to averaging per-class thresholds: (0.40 + 0.20) / 2 = 0.30.
        Assert.Equal(0.30, ModelEvaluationInterpreter.GetMacroOptimalConfidence(report)!.Value, 4);
    }

    /// <summary>Verifies UTC training date resolution picks the newest valid timestamp across sources.</summary>
    [Fact]
    public void ResolveTrainingDateUtc_PicksNewestValidTimestamp()
    {
        var meta = new ModelsMetadataInfo { TrainedAtUtc = "2026-12-29T10:00:00Z" };
        var fdi = new ModelEvalReport { TrainedAtUtc = "2026-12-30T21:00:00Z" };
        var disease = new ModelEvalReport { TrainedAtUtc = "2026-12-30T23:30:00+00:00" };

        var resolved = ModelEvaluationInterpreter.ResolveTrainingDateUtc(meta, fdi, disease);

        Assert.NotNull(resolved);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 23, 30, 0, TimeSpan.Zero), resolved.Value);
        Assert.Null(ModelEvaluationInterpreter.ResolveTrainingDateUtc(null, null, null));
    }

    /// <summary>
    /// Verifies per-class confidence threshold resolution maps each pathology in order, clamps
    /// extreme validation outliers into safe bounds, and falls back to default when absent.
    /// </summary>
    [Fact]
    public void ResolvePerClassConfThresholds_MapsClampsAndFallsBackCleanly()
    {
        string[] diseaseClasses = ["Impacted", "Caries", "Periapical Lesion", "Deep Caries"];

        // Null report falls back cleanly to uniform default threshold.
        var fallback = ModelEvaluationInterpreter.ResolvePerClassConfThresholds(null, diseaseClasses, 0.25f);
        Assert.Equal([0.25f, 0.25f, 0.25f, 0.25f], fallback);

        // Realistic v8 disease report values pass through unmodified within [0.10, 0.75].
        var realisticReport = new ModelEvalReport
        {
            Pipeline = "disease",
            OptimalConfThresholds = new Dictionary<string, ClassThresholdInfo>
            {
                ["Impacted"] = new() { BestConf = 0.6066 },
                ["Caries"] = new() { BestConf = 0.1562 },
                ["Periapical Lesion"] = new() { BestConf = 0.2172 },
                ["Deep Caries"] = new() { BestConf = 0.2603 }
            }
        };
        var resolved = ModelEvaluationInterpreter.ResolvePerClassConfThresholds(realisticReport, diseaseClasses, 0.25f);
        Assert.Equal(0.6066f, resolved[0], 4);
        Assert.Equal(0.1562f, resolved[1], 4);
        Assert.Equal(0.2172f, resolved[2], 4);
        Assert.Equal(0.2603f, resolved[3], 4);

        // Extreme outliers and missing/non-finite entries are safely clamped or defaulted.
        var outlierReport = new ModelEvalReport
        {
            Pipeline = "disease",
            OptimalConfThresholds = new Dictionary<string, ClassThresholdInfo>
            {
                ["Impacted"] = new() { BestConf = 0.99 },
                ["Caries"] = new() { BestConf = 0.01 },
                ["Periapical Lesion"] = new() { BestConf = double.NaN }
            }
        };
        var clamped = ModelEvaluationInterpreter.ResolvePerClassConfThresholds(outlierReport, diseaseClasses, 0.25f);
        Assert.Equal(ModelEvaluationInterpreter.MaxSafeConfThreshold, clamped[0], 4);
        Assert.Equal(ModelEvaluationInterpreter.MinSafeConfThreshold, clamped[1], 4);
        Assert.Equal(0.25f, clamped[2], 4);
        Assert.Equal(0.25f, clamped[3], 4);
    }

    /// <summary>
    /// Verifies crop-padding resolution stays backwards-compatible (symmetric) for legacy Tier 2
    /// reports and activates directional apical padding when recorded in Tier 2.5 reports.
    /// </summary>
    [Fact]
    public void ResolveCropPadding_SupportsLegacySymmetricAndTier25DirectionalMetadata()
    {
        // Legacy report without crop_padding falls back to symmetric 0.25 / 0.30.
        var legacy = ModelEvaluationInterpreter.ResolveCropPadding(null);
        Assert.False(legacy.DirectionalApical);
        Assert.Equal(0.25f, legacy.PadX, 4);
        Assert.Equal(0.30f, legacy.PadY, 4);

        const string tier25Json = """
        {
          "pipeline": "disease_crop",
          "mode": "tooth_crop",
          "imgsz": 260,
          "crop_padding": {
            "mode": "directional_apical",
            "pad_x": 0.25,
            "pad_y": 0.30,
            "pad_apical": 0.50,
            "pad_occlusal": 0.15
          },
          "box": { "mAP50": 0.72, "mAP50_95": 0.72, "precision": 0.76, "recall": 0.65 }
        }
        """;

        var report = ModelEvaluationInterpreter.ParseEvalReportJson(tier25Json);
        Assert.NotNull(report);
        Assert.Equal(260, report.ImgSz);

        var dirPad = ModelEvaluationInterpreter.ResolveCropPadding(report);
        Assert.True(dirPad.DirectionalApical);
        Assert.Equal(0.25f, dirPad.PadX, 4);
        Assert.Equal(0.50f, dirPad.PadApical, 4);
        Assert.Equal(0.15f, dirPad.PadOcclusal, 4);
    }
}
