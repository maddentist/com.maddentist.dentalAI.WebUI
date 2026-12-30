using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for <see cref="DentalChartEditor"/> covering FDI reassignment/swapping,
/// presence and pathology toggling, manual contour bounding-box derivation, and diff tracking.
/// </summary>
public sealed class DentalChartEditorTests
{
    /// <summary>
    /// Builds a minimal representative baseline chart containing one diseased tooth (16),
    /// one sound tooth (17), and two absent wisdom-tooth slots (18, 48).
    /// </summary>
    private static List<ToothResult> CreateSampleChart() =>
    [
        new("16", "Caries (85%)", true, false, 0.92f, 100, 200, 180, 350,
            [new(100, 200), new(180, 200), new(180, 350), new(100, 350)],
            [new(PathologyKind.Caries, "Caries", 0.85f)]),
        new("17", "Sound", true, true, 0.88f, 20, 200, 95, 345,
            [new(20, 200), new(95, 200), new(95, 345), new(20, 345)],
            []),
        DentalChartEditor.CreateAbsentTooth("18"),
        DentalChartEditor.CreateAbsentTooth("48")
    ];

    /// <summary>
    /// Verifies that adding a manual pathology marks the tooth diseased and modified,
    /// and toggling it back off automatically restores Sound status and clears <c>IsModified</c>.
    /// </summary>
    [Fact]
    public void TogglePathology_AddAndRemoveManualPathology_UpdatesSoundAndModifiedFlags()
    {
        var original = CreateSampleChart();
        var origByFdi = original.ToDictionary(t => t.Fdi);

        // Step 1: Add manual Deep Caries to sound tooth 17.
        var edited = DentalChartEditor.TogglePathology(original, origByFdi, "17", PathologyKind.DeepCaries);
        var tooth17 = edited.Single(t => t.Fdi == "17");
        Assert.False(tooth17.IsSound);
        Assert.True(tooth17.IsModified);
        var added = Assert.Single(tooth17.Pathologies);
        Assert.Equal(PathologyKind.DeepCaries, added.Kind);
        Assert.True(added.IsManual);

        // Step 2: Removing it returns tooth 17 to baseline Sound and clears IsModified automatically.
        var reverted = DentalChartEditor.TogglePathology(edited, origByFdi, "17", PathologyKind.DeepCaries);
        var tooth17Reverted = reverted.Single(t => t.Fdi == "17");
        Assert.True(tooth17Reverted.IsSound);
        Assert.False(tooth17Reverted.IsModified);
        Assert.Empty(tooth17Reverted.Pathologies);
    }

    /// <summary>
    /// Verifies that removing an AI-detected pathology and re-enabling it on the unchanged tooth
    /// restores the original AI confidence score (<c>IsManual = false</c>) and clears <c>IsModified</c>.
    /// </summary>
    [Fact]
    public void TogglePathology_ReenablingOriginalAiPathology_RestoresAiScoreAndClearsModified()
    {
        var original = CreateSampleChart();
        var origByFdi = original.ToDictionary(t => t.Fdi);

        var removed = DentalChartEditor.TogglePathology(original, origByFdi, "16", PathologyKind.Caries);
        Assert.True(removed.Single(t => t.Fdi == "16").IsModified);

        var restored = DentalChartEditor.TogglePathology(removed, origByFdi, "16", PathologyKind.Caries);
        var tooth16 = restored.Single(t => t.Fdi == "16");
        Assert.False(tooth16.IsModified);
        var pathology = Assert.Single(tooth16.Pathologies);
        Assert.False(pathology.IsManual);
        Assert.Equal(0.85f, pathology.Score, 3);
    }

    /// <summary>
    /// Verifies that reassigning a Present tooth onto an Absent FDI slot transfers its geometry
    /// and pathologies to the destination slot and marks the original slot Absent.
    /// </summary>
    [Fact]
    public void ReassignFdi_ToAbsentSlot_MovesGeometryAndMarksSourceAbsent()
    {
        var original = CreateSampleChart();
        var origByFdi = original.ToDictionary(t => t.Fdi);

        var moved = DentalChartEditor.ReassignFdi(original, origByFdi, "16", "18");
        var slot16 = moved.Single(t => t.Fdi == "16");
        var slot18 = moved.Single(t => t.Fdi == "18");

        Assert.False(slot16.IsPresent);
        Assert.True(slot16.IsModified);
        Assert.True(slot18.IsPresent);
        Assert.True(slot18.IsModified);
        Assert.Equal(100f, slot18.X1);
        Assert.Equal(PathologyKind.Caries, Assert.Single(slot18.Pathologies).Kind);
    }

    /// <summary>
    /// Verifies that reassigning a Present tooth onto another Present slot swaps both teeth cleanly
    /// and that swapping them back restores both <c>IsModified</c> flags to <c>false</c>.
    /// </summary>
    [Fact]
    public void ReassignFdi_BetweenTwoPresentTeeth_SwapsAndSwappingBackClearsModified()
    {
        var original = CreateSampleChart();
        var origByFdi = original.ToDictionary(t => t.Fdi);

        var swapped = DentalChartEditor.ReassignFdi(original, origByFdi, "16", "17");
        Assert.True(swapped.Single(t => t.Fdi == "16").IsModified);
        Assert.True(swapped.Single(t => t.Fdi == "17").IsModified);
        Assert.Equal(20f, swapped.Single(t => t.Fdi == "16").X1);
        Assert.Equal(100f, swapped.Single(t => t.Fdi == "17").X1);

        var swappedBack = DentalChartEditor.ReassignFdi(swapped, origByFdi, "17", "16");
        Assert.False(swappedBack.Single(t => t.Fdi == "16").IsModified);
        Assert.False(swappedBack.Single(t => t.Fdi == "17").IsModified);
    }

    /// <summary>
    /// Verifies that applying a manually traced contour clamps out-of-bounds coordinates to image
    /// dimensions, computes exact bounding-box extremes, and sets <c>IsManualContour = true</c>.
    /// </summary>
    [Fact]
    public void ApplyManualContour_ClampsCoordinatesDerivesBoundingBoxAndMarksManual()
    {
        var original = CreateSampleChart();
        var origByFdi = original.ToDictionary(t => t.Fdi);
        var rawPoints = new List<Point2D> { new(-15, 190), new(60, 195), new(55, 340), new(5, 360) };

        var updated = DentalChartEditor.ApplyManualContour(original, origByFdi, "18", rawPoints, 1000, 350);
        Assert.NotNull(updated);

        var tooth18 = updated!.Single(t => t.Fdi == "18");
        Assert.True(tooth18.IsPresent);
        Assert.True(tooth18.IsSound);
        Assert.True(tooth18.IsModified);
        Assert.True(tooth18.IsManualContour);
        Assert.Equal(0f, tooth18.X1);
        Assert.Equal(190f, tooth18.Y1);
        Assert.Equal(60f, tooth18.X2);
        Assert.Equal(350f, tooth18.Y2);
    }

    /// <summary>
    /// Verifies that redrawing the contour of an already-Present diseased tooth preserves its pathologies.
    /// </summary>
    [Fact]
    public void ApplyManualContour_RedrawingPresentTooth_PreservesExistingPathologies()
    {
        var original = CreateSampleChart();
        var origByFdi = original.ToDictionary(t => t.Fdi);
        var rawPoints = new List<Point2D> { new(105, 205), new(175, 205), new(175, 345), new(105, 345) };

        var updated = DentalChartEditor.ApplyManualContour(original, origByFdi, "16", rawPoints, 1000, 500);
        Assert.NotNull(updated);

        var tooth16 = updated!.Single(t => t.Fdi == "16");
        Assert.True(tooth16.IsModified);
        Assert.True(tooth16.IsManualContour);
        Assert.Equal(PathologyKind.Caries, Assert.Single(tooth16.Pathologies).Kind);
    }

    /// <summary>
    /// Verifies that contours with fewer than 3 vertices or micro-polygons (&lt; 4px) are rejected safely.
    /// </summary>
    [Fact]
    public void ApplyManualContour_RejectsDegeneratePolygons()
    {
        var original = CreateSampleChart();
        var origByFdi = original.ToDictionary(t => t.Fdi);

        Assert.Null(DentalChartEditor.ApplyManualContour(original, origByFdi, "18", [new(10, 10), new(20, 20)], 1000, 500));
        Assert.Null(DentalChartEditor.ApplyManualContour(original, origByFdi, "18", [new(10, 10), new(12, 10), new(11, 12)], 1000, 500));
    }

    /// <summary>
    /// Verifies that per-tooth reset restores only the target FDI slot while preserving edits on other teeth.
    /// </summary>
    [Fact]
    public void ResetTooth_RestoresSingleSlotWithoutAffectingOtherModifiedTeeth()
    {
        var original = CreateSampleChart();
        var origByFdi = original.ToDictionary(t => t.Fdi);

        var step1 = DentalChartEditor.TogglePresent(original, origByFdi, "16", false);
        var step2 = DentalChartEditor.TogglePathology(step1, origByFdi, "17", PathologyKind.Impacted);
        var reset16 = DentalChartEditor.ResetTooth(step2, origByFdi, "16");

        Assert.False(reset16.Single(t => t.Fdi == "16").IsModified);
        Assert.True(reset16.Single(t => t.Fdi == "16").IsPresent);
        Assert.True(reset16.Single(t => t.Fdi == "17").IsModified);
    }
}
