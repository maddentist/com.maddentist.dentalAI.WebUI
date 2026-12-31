using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for <see cref="DentalInferenceService"/> IoU calculation and dual-model FDI/pathology fusion.
/// </summary>
public sealed class DentalInferenceMergeTests
{
    /// <summary>
    /// Verifies axis-aligned bounding-box IoU across identical, disjoint, and 50%-overlapping boxes.
    /// </summary>
    [Fact]
    public void ComputeIoU_ReturnsExpectedOverlapRatios()
    {
        var boxA = new Detection(0, 0.9f, 0, 0, 100, 100, []);
        var boxIdentical = new Detection(1, 0.8f, 0, 0, 100, 100, []);
        var boxDisjoint = new Detection(1, 0.8f, 200, 200, 300, 300, []);
        var boxHalf = new Detection(1, 0.8f, 50, 0, 150, 100, []);

        Assert.Equal(1.0f, DentalInferenceService.ComputeIoU(boxA, boxIdentical), 4);
        Assert.Equal(0.0f, DentalInferenceService.ComputeIoU(boxA, boxDisjoint), 4);
        // Intersection = 50*100 = 5000; Union = 10000 + 10000 - 5000 = 15000 -> 1/3.
        Assert.Equal(1f / 3f, DentalInferenceService.ComputeIoU(boxA, boxHalf), 4);
    }

    /// <summary>
    /// Verifies that dual-model merging emits all 32 FDI slots, keeps the highest-confidence prediction
    /// when duplicate FDI detections occur, attaches only pathologies overlapping above <c>minIoU</c>,
    /// and marks undetected slots Absent.
    /// </summary>
    [Fact]
    public void MergeTeethAndDiseases_DeduplicatesFdiAndAttachesOverlappingPathologies()
    {
        // Class index 0 = FDI "11" (duplicate with lower & higher scores), class index 5 = FDI "16".
        var teeth = new List<Detection>
        {
            new(ClassId: 0, Score: 0.60f, X1: 900, Y1: 200, X2: 960, Y2: 360, Polygon: []),
            new(ClassId: 0, Score: 0.95f, X1: 905, Y1: 202, X2: 965, Y2: 362, Polygon: [new(905, 202), new(965, 202), new(965, 362)]),
            new(ClassId: 5, Score: 0.88f, X1: 500, Y1: 220, X2: 600, Y2: 380, Polygon: [new(500, 220), new(600, 220), new(600, 380)])
        };

        // Disease class 1 = Caries overlapping FDI 16 strongly; class 2 = Periapical Lesion far away.
        var diseases = new List<Detection>
        {
            new(ClassId: 1, Score: 0.82f, X1: 510, Y1: 230, X2: 590, Y2: 370, Polygon: []),
            new(ClassId: 2, Score: 0.77f, X1: 10, Y1: 10, X2: 50, Y2: 50, Polygon: [])
        };

        var merged = DentalInferenceService.MergeTeethAndDiseases(teeth, diseases, minIoU: 0.25f);

        Assert.Equal(32, merged.Count);

        var tooth11 = merged.Single(t => t.Fdi == "11");
        Assert.True(tooth11.IsPresent);
        Assert.True(tooth11.IsSound);
        Assert.Equal(0.95f, tooth11.ToothScore, 3); // Kept highest-confidence duplicate.

        var tooth16 = merged.Single(t => t.Fdi == "16");
        Assert.True(tooth16.IsPresent);
        Assert.False(tooth16.IsSound);
        var finding = Assert.Single(tooth16.Pathologies);
        Assert.Equal(PathologyKind.Caries, finding.Kind);
        Assert.Equal(0.82f, finding.Score, 3);

        var tooth48 = merged.Single(t => t.Fdi == "48");
        Assert.False(tooth48.IsPresent);
    }

    /// <summary>
    /// Verifies Tier 2 per-tooth crop classification fusion: attaches every co-occurring pathology
    /// exceeding its class-specific cutoff (sorted highest confidence first), marks sub-threshold
    /// teeth Sound, and leaves undetected slots Absent.
    /// </summary>
    [Fact]
    public void MergeTeethAndCropPredictions_AppliesPerClassThresholdsAndSupportsMultiLabel()
    {
        // Class index 0 = FDI "11", class index 29 = FDI "46"
        var teeth = new List<Detection>
        {
            new(ClassId: 0, Score: 0.94f, X1: 900, Y1: 200, X2: 960, Y2: 360, Polygon: []),
            new(ClassId: 29, Score: 0.91f, X1: 420, Y1: 520, X2: 530, Y2: 710, Polygon: [])
        };

        var cropPredictions = new List<ToothCropPrediction>
        {
            // Tooth 11: all scores below cutoffs -> Sound
            new("11", [0.40f, 0.10f, 0.15f, 0.20f]),
            // Tooth 46: Deep Caries (0.72 >= 0.30) AND Periapical Lesion (0.51 >= 0.25); Impacted (0.35 < 0.60) excluded
            new("46", [0.35f, 0.12f, 0.51f, 0.72f], [
                new CropHeatmapResult(3, 400, 480, 550, 740, "data:image/png;base64,AAAA"),
                new CropHeatmapResult(2, 400, 480, 550, 740, "data:image/png;base64,BBBB")
            ])
        };

        float[] thresholds = [0.60f, 0.20f, 0.25f, 0.30f];
        var merged = DentalInferenceService.MergeTeethAndCropPredictions(teeth, cropPredictions, thresholds);

        Assert.Equal(32, merged.Count);

        var tooth11 = merged.Single(t => t.Fdi == "11");
        Assert.True(tooth11.IsPresent);
        Assert.True(tooth11.IsSound);
        Assert.Empty(tooth11.Pathologies);

        var tooth46 = merged.Single(t => t.Fdi == "46");
        Assert.True(tooth46.IsPresent);
        Assert.False(tooth46.IsSound);
        Assert.Equal(2, tooth46.Pathologies.Count);
        Assert.Equal(PathologyKind.DeepCaries, tooth46.Pathologies[0].Kind);
        Assert.NotNull(tooth46.Pathologies[0].Heatmap);
        Assert.Equal("data:image/png;base64,AAAA", tooth46.Pathologies[0].Heatmap!.DataUrl);
        Assert.Equal(PathologyKind.PeriapicalLesion, tooth46.Pathologies[1].Kind);
        Assert.NotNull(tooth46.Pathologies[1].Heatmap);
        Assert.Equal("data:image/png;base64,BBBB", tooth46.Pathologies[1].Heatmap!.DataUrl);

        Assert.False(merged.Single(t => t.Fdi == "38").IsPresent);
    }
}
