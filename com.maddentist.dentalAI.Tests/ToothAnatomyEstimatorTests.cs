using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for <see cref="ToothAnatomyEstimator"/> covering anatomical bounding-box interpolation,
/// distal extrapolation, missing-tooth prioritization, centroid FDI inference, and edge-clamped zoom math.
/// </summary>
public sealed class ToothAnatomyEstimatorTests
{
    /// <summary>
    /// Creates a synthetic Present sound <see cref="ToothResult"/> centered at (<paramref name="cx"/>, <paramref name="cy"/>).
    /// </summary>
    private static ToothResult MakeTooth(string fdi, float cx, float cy, float w = 80f, float h = 180f) => new(
        Fdi: fdi,
        Status: "Sound",
        IsPresent: true,
        IsSound: true,
        ToothScore: 0.9f,
        X1: cx - w / 2f,
        Y1: cy - h / 2f,
        X2: cx + w / 2f,
        Y2: cy + h / 2f,
        Polygon: [new(cx - w / 2f, cy - h / 2f), new(cx + w / 2f, cy - h / 2f), new(cx + w / 2f, cy + h / 2f)],
        Pathologies: []);

    /// <summary>
    /// Verifies that an absent tooth bounded by mesial and distal neighbors (14 and 16) is placed at
    /// their exact linear midpoint.
    /// </summary>
    [Fact]
    public void EstimateAnatomicalToothBox_InterpolatesMidpointBetweenMesialAndDistalNeighbors()
    {
        var results = new List<ToothResult>
        {
            MakeTooth("14", cx: 700, cy: 360),
            DentalChartEditor.CreateAbsentTooth("15"),
            MakeTooth("16", cx: 500, cy: 380)
        };
        var byFdi = results.ToDictionary(t => t.Fdi);

        var box = ToothAnatomyEstimator.EstimateAnatomicalToothBox(results, byFdi, "15", 2000, 1000);
        float estCx = (box.X1 + box.X2) * 0.5f;
        float estCy = (box.Y1 + box.Y2) * 0.5f;

        Assert.Equal(600f, estCx, 1);
        Assert.Equal(370f, estCy, 1);
    }

    /// <summary>
    /// Verifies that a missing distal-end tooth (wisdom tooth 18) extrapolates outward in the
    /// correct quadrant direction (-X for Q1) using the observed inter-tooth spacing from 16 and 17.
    /// </summary>
    [Fact]
    public void EstimateAnatomicalToothBox_ExtrapolatesDistallyForWisdomTooth()
    {
        var results = new List<ToothResult>
        {
            MakeTooth("16", cx: 500, cy: 380, w: 80, h: 180),
            MakeTooth("17", cx: 420, cy: 380, w: 80, h: 180),
            DentalChartEditor.CreateAbsentTooth("18")
        };
        var byFdi = results.ToDictionary(t => t.Fdi);

        var box = ToothAnatomyEstimator.EstimateAnatomicalToothBox(results, byFdi, "18", 2000, 1000);
        float estCx = (box.X1 + box.X2) * 0.5f;

        // Moving distally in Q1 goes left (-X): 500 -> 420 -> ~340.
        Assert.Equal(340f, estCx, 1);
    }

    /// <summary>
    /// Verifies that "Add tooth" prioritizes a bounded interior arch gap (15) over a missing wisdom tooth (18).
    /// </summary>
    [Fact]
    public void PickMostLogicalMissingFdi_PrioritizesInteriorGapOverWisdomTooth()
    {
        var results = new List<ToothResult>
        {
            DentalChartEditor.CreateAbsentTooth("18"),
            MakeTooth("17", cx: 420, cy: 380),
            MakeTooth("16", cx: 500, cy: 380),
            DentalChartEditor.CreateAbsentTooth("15"),
            MakeTooth("14", cx: 660, cy: 380)
        };
        var byFdi = results.ToDictionary(t => t.Fdi);

        var picked = ToothAnatomyEstimator.PickMostLogicalMissingFdi(results, byFdi, selectedTooth: null);
        Assert.Equal("15", picked);
    }

    /// <summary>
    /// Verifies that centroid-based FDI suggestion selects the right quadrant and tooth rank
    /// relative to the detected midline and occlusal plane.
    /// </summary>
    [Fact]
    public void SuggestBestAbsentFdi_SelectsCorrectQuadrantAndRankFromCentroid()
    {
        var results = new List<ToothResult>
        {
            MakeTooth("11", cx: 940, cy: 350),
            MakeTooth("21", cx: 1060, cy: 350),
            MakeTooth("41", cx: 940, cy: 650),
            MakeTooth("31", cx: 1060, cy: 650),
            DentalChartEditor.CreateAbsentTooth("16"),
            DentalChartEditor.CreateAbsentTooth("26"),
            DentalChartEditor.CreateAbsentTooth("36"),
            DentalChartEditor.CreateAbsentTooth("46")
        };

        // Lower-left viewer side (cx > midX, cy > midY) -> Quadrant 3 -> FDI 36.
        var suggested = ToothAnatomyEstimator.SuggestBestAbsentFdi(results, cx: 1550, cy: 660, 2000, 1000);
        Assert.Equal("36", suggested);
    }

    /// <summary>
    /// Verifies that zoom panning near radiograph borders clamps translate percentages within
    /// <c>[-maxPan, +maxPan]</c> so empty canvas margins are never pulled into view.
    /// </summary>
    [Fact]
    public void ComputeZoomPan_ClampsPanOffsetsWithinMaxPanBounds()
    {
        var cornerBox = (X1: 5f, Y1: 5f, X2: 85f, Y2: 185f);
        var (scale, tx, ty) = ToothAnatomyEstimator.ComputeZoomPan(cornerBox, 2000, 1000, forDrawing: true);

        Assert.InRange(scale, 2.0f, 3.2f);
        float maxPan = (0.5f - (0.5f / scale)) * 100f;
        Assert.InRange(tx, -maxPan - 0.01f, maxPan + 0.01f);
        Assert.InRange(ty, -maxPan - 0.01f, maxPan + 0.01f);
    }
}
