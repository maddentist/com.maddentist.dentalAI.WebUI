using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for <see cref="ToothArchCorrector"/> verifying conservative anatomical FDI
/// post-processing: distinct duplicate-FDI collision rescue, cross-midline rescue, adjacent
/// inversion repair, and clinical safety guards for overlapping duplicates and ectopic teeth.
/// </summary>
public sealed class ToothArchCorrectorTests
{
    /// <summary>Maps an FDI code string (e.g. <c>"14"</c>) to its canonical 0..31 YOLO class index.</summary>
    private static int FdiClassId(string fdi)
    {
        int q = fdi[0] - '1'; // 0..3
        int n = fdi[1] - '1'; // 0..7
        return q * 8 + n;
    }

    /// <summary>Helper creating a tooth detection centered at (<paramref name="cx"/>, <paramref name="cy"/>).</summary>
    private static Detection MakeTooth(string fdi, float cx, float cy, float score = 0.90f, float w = 60f, float h = 120f) =>
        new(FdiClassId(fdi), score, cx - w * 0.5f, cy - h * 0.5f, cx + w * 0.5f, cy + h * 0.5f, []);

    /// <summary>An already anatomically ordered arch must pass through completely untouched.</summary>
    [Fact]
    public void CorrectAndDeduplicate_LeavesValidArchUntouched()
    {
        var raw = new List<Detection>
        {
            MakeTooth("16", 220, 300),
            MakeTooth("15", 290, 300),
            MakeTooth("14", 360, 300),
            MakeTooth("11", 470, 300),
            MakeTooth("21", 540, 300),
            MakeTooth("24", 650, 300),
            MakeTooth("25", 720, 300)
        };

        var result = ToothArchCorrector.CorrectAndDeduplicate(raw);

        Assert.Equal(7, result.Count);
        Assert.Equal(290f, (result["15"].X1 + result["15"].X2) * 0.5f, 1);
        Assert.Equal(360f, (result["14"].X1 + result["14"].X2) * 0.5f, 1);
        Assert.Equal(650f, (result["24"].X1 + result["24"].X2) * 0.5f, 1);
        Assert.Equal(720f, (result["25"].X1 + result["25"].X2) * 0.5f, 1);
    }

    /// <summary>Two heavily overlapping boxes with the same FDI represent one physical tooth and do not create a neighbor.</summary>
    [Fact]
    public void CorrectAndDeduplicate_DiscardsOverlappingDuplicateSamePhysicalTooth()
    {
        var raw = new List<Detection>
        {
            MakeTooth("14", 360, 300, score: 0.92f),
            MakeTooth("14", 368, 302, score: 0.75f) // High IoU with primary 14
        };

        var result = ToothArchCorrector.CorrectAndDeduplicate(raw);

        Assert.Single(result);
        Assert.Equal(0.92f, result["14"].Score, 3);
    }

    /// <summary>Two distinct physical teeth labeled "14" rescue the distal tooth into vacant slot "15".</summary>
    [Fact]
    public void CorrectAndDeduplicate_RescuesDistinctDuplicateIntoVacantAdjacentSlot()
    {
        var raw = new List<Detection>
        {
            MakeTooth("16", 220, 300, score: 0.91f),
            MakeTooth("14", 360, 300, score: 0.88f), // Primary 14
            MakeTooth("14", 290, 300, score: 0.78f), // Distinct tooth distal to 14 where 15 is vacant
            MakeTooth("13", 430, 300, score: 0.90f)
        };

        var result = ToothArchCorrector.CorrectAndDeduplicate(raw);

        Assert.Equal(4, result.Count);
        Assert.True(result.ContainsKey("15"));
        Assert.Equal(290f, (result["15"].X1 + result["15"].X2) * 0.5f, 1);
        Assert.Equal(360f, (result["14"].X1 + result["14"].X2) * 0.5f, 1);
    }

    /// <summary>Two distinct central incisors labeled "11" rescue the viewer-right incisor across the midline into vacant "21".</summary>
    [Fact]
    public void CorrectAndDeduplicate_RescuesDistinctMidlineDuplicateIntoContralateralCentralIncisor()
    {
        var raw = new List<Detection>
        {
            MakeTooth("12", 400, 300, score: 0.92f),
            MakeTooth("11", 470, 300, score: 0.90f),
            MakeTooth("11", 540, 300, score: 0.81f), // Physically on viewer-right midline -> vacant 21
            MakeTooth("22", 610, 300, score: 0.93f)
        };

        var result = ToothArchCorrector.CorrectAndDeduplicate(raw);

        Assert.Equal(4, result.Count);
        Assert.True(result.ContainsKey("21"));
        Assert.Equal(540f, (result["21"].X1 + result["21"].X2) * 0.5f, 1);
    }

    /// <summary>Low-confidence duplicate collisions below the safety cutoff are ignored.</summary>
    [Fact]
    public void CorrectAndDeduplicate_IgnoresLowConfidenceOrphanCollision()
    {
        var raw = new List<Detection>
        {
            MakeTooth("14", 360, 300, score: 0.88f),
            MakeTooth("14", 290, 300, score: 0.28f) // Below MinRescueConfidence (0.35)
        };

        var result = ToothArchCorrector.CorrectAndDeduplicate(raw);

        Assert.Single(result);
        Assert.False(result.ContainsKey("15"));
    }

    /// <summary>Repairs unmistakable horizontal inversions between adjacent erupted premolars in Q1 and Q2.</summary>
    [Fact]
    public void CorrectAndDeduplicate_RepairsAdjacentPremolarSwapsInBothUpperQuadrants()
    {
        var raw = new List<Detection>
        {
            // Q1 (18 -> 11 left-to-right): 15 and 14 swapped!
            MakeTooth("16", 220, 300),
            MakeTooth("14", 290, 300), // Physically distal -> should be 15
            MakeTooth("15", 360, 300), // Physically mesial -> should be 14
            MakeTooth("13", 430, 300),
            // Q2 (21 -> 28 left-to-right): 24 and 25 swapped!
            MakeTooth("23", 580, 300),
            MakeTooth("25", 650, 300), // Physically mesial -> should be 24
            MakeTooth("24", 720, 300), // Physically distal -> should be 25
            MakeTooth("26", 790, 300)
        };

        var result = ToothArchCorrector.CorrectAndDeduplicate(raw);

        Assert.Equal(290f, (result["15"].X1 + result["15"].X2) * 0.5f, 1);
        Assert.Equal(360f, (result["14"].X1 + result["14"].X2) * 0.5f, 1);
        Assert.Equal(650f, (result["24"].X1 + result["24"].X2) * 0.5f, 1);
        Assert.Equal(720f, (result["25"].X1 + result["25"].X2) * 0.5f, 1);
    }

    /// <summary>Clinical guard: vertically displaced ectopic/impacted canines must NOT be swapped with adjacent erupted incisors.</summary>
    [Fact]
    public void CorrectAndDeduplicate_DoesNotSwapVerticallyDisplacedImpactedCanine()
    {
        var raw = new List<Detection>
        {
            // Ectopic impacted upper canine 13 sitting high in the maxilla above lateral incisor 12
            MakeTooth("12", 420, 330, score: 0.91f),
            MakeTooth("13", 450, 210, score: 0.87f) // |cy diff| = 120 > 0.65 * 120 = 78 -> protected!
        };

        var result = ToothArchCorrector.CorrectAndDeduplicate(raw);

        Assert.Equal(420f, (result["12"].X1 + result["12"].X2) * 0.5f, 1);
        Assert.Equal(450f, (result["13"].X1 + result["13"].X2) * 0.5f, 1);
    }
}
