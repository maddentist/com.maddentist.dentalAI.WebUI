using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Pure geometric and anatomical heuristics for panoramic dental radiographs:
/// inferring the most plausible missing FDI slot from a traced contour centroid, prioritizing
/// missing arch gaps for "Add tooth", estimating an absent tooth's anatomical bounding box from
/// neighboring detections, and computing edge-clamped CSS zoom/pan transforms.
/// </summary>
public static class ToothAnatomyEstimator
{
    /// <summary>
    /// Infers the most plausible absent FDI code for a newly drawn contour centered at
    /// (<paramref name="cx"/>, <paramref name="cy"/>) by determining its quadrant relative to the
    /// detected arch midline and occlusal plane and matching its normalized horizontal distance.
    /// </summary>
    /// <param name="results">Current 32-tooth chart used to locate detected arch geometry and absent slots.</param>
    /// <param name="cx">Horizontal center of the newly traced contour in native image pixels.</param>
    /// <param name="cy">Vertical center of the newly traced contour in native image pixels.</param>
    /// <param name="imageWidth">Natural radiograph width in pixels.</param>
    /// <param name="imageHeight">Natural radiograph height in pixels.</param>
    /// <returns>Suggested absent FDI code, or <c>null</c> if all 32 slots are already Present.</returns>
    public static string? SuggestBestAbsentFdi(
        IReadOnlyList<ToothResult> results,
        float cx,
        float cy,
        int imageWidth,
        int imageHeight)
    {
        var absent = results.Where(t => !t.IsPresent).Select(t => t.Fdi).ToHashSet();
        if (absent.Count == 0) return null;

        // Estimate midline X and occlusal Y from existing detected teeth (falling back to image center).
        var presentWithGeom = results.Where(t => t.IsPresent && t.HasGeometry).ToList();
        float midX = presentWithGeom.Count >= 4
            ? presentWithGeom.Average(t => (t.X1 + t.X2) * 0.5f)
            : imageWidth * 0.5f;
        float midY = presentWithGeom.Count >= 4
            ? presentWithGeom.Average(t => (t.Y1 + t.Y2) * 0.5f)
            : imageHeight * 0.5f;

        bool isRightSide = cx < midX; // Patient's anatomical right appears on the viewer's left.
        bool isUpper = cy < midY;

        string[] quadrantFromMidline = (isUpper, isRightSide) switch
        {
            (true, true) => ["11", "12", "13", "14", "15", "16", "17", "18"],
            (true, false) => ["21", "22", "23", "24", "25", "26", "27", "28"],
            (false, true) => ["41", "42", "43", "44", "45", "46", "47", "48"],
            (false, false) => ["31", "32", "33", "34", "35", "36", "37", "38"]
        };

        var absentInQuadrant = quadrantFromMidline.Where(absent.Contains).ToList();
        if (absentInQuadrant.Count > 0)
        {
            float halfSpan = MathF.Max(1f, isRightSide ? midX : (imageWidth - midX));
            float normDist = Math.Clamp(MathF.Abs(cx - midX) / halfSpan, 0f, 1f);
            float estimatedRank = 1f + Math.Clamp((normDist - 0.04f) / 0.78f, 0f, 1f) * 7f;
            return absentInQuadrant
                .OrderBy(fdi => MathF.Abs((fdi[1] - '0') - estimatedRank))
                .First();
        }

        // Fallback if all 8 teeth in the target quadrant are already marked Present.
        return absent.OrderBy(f => f, StringComparer.Ordinal).First();
    }

    /// <summary>
    /// Chooses the most logical missing FDI slot to zoom toward when the user clicks "Add tooth"
    /// without pre-selecting an absent tooth: prioritizes interior arch gaps bounded on both sides,
    /// then non-wisdom teeth adjacent to detected teeth, then any adjacent absent tooth.
    /// </summary>
    /// <param name="results">Current 32-tooth chart list.</param>
    /// <param name="resultsByFdi">O(1) FDI lookup dictionary for neighbor checks.</param>
    /// <param name="selectedTooth">Currently selected tooth (returned directly if it is Absent).</param>
    /// <returns>Most logical absent FDI code, or <c>null</c> when no absent slots remain.</returns>
    public static string? PickMostLogicalMissingFdi(
        IReadOnlyList<ToothResult> results,
        IReadOnlyDictionary<string, ToothResult> resultsByFdi,
        ToothResult? selectedTooth)
    {
        if (selectedTooth is { IsPresent: false } selectedAbsent)
        {
            return selectedAbsent.Fdi;
        }

        var absentList = results.Where(t => !t.IsPresent).Select(t => t.Fdi).ToList();
        if (absentList.Count == 0) return null;

        bool HasNeighbor(string fdi, int delta)
        {
            int rank = (fdi[1] - '0') + delta;
            if (rank < 1 || rank > 8) return false;
            var neighbor = $"{fdi[0]}{rank}";
            return resultsByFdi.TryGetValue(neighbor, out var t) && t.IsPresent && t.HasGeometry;
        }

        // Priority 1: Interior arch gap bounded on both mesial and distal sides.
        var interiorGap = absentList.FirstOrDefault(fdi => HasNeighbor(fdi, -1) && HasNeighbor(fdi, 1));
        if (interiorGap is not null) return interiorGap;

        // Priority 2: Non-wisdom tooth adjacent to a detected tooth.
        var adjacentNonWisdom = absentList.FirstOrDefault(fdi =>
            fdi[1] != '8' && (HasNeighbor(fdi, -1) || HasNeighbor(fdi, 1)));
        if (adjacentNonWisdom is not null) return adjacentNonWisdom;

        // Priority 3: Any absent tooth adjacent to a detected tooth (e.g., wisdom tooth next to 7).
        var adjacentAny = absentList.FirstOrDefault(fdi => HasNeighbor(fdi, -1) || HasNeighbor(fdi, 1));
        if (adjacentAny is not null) return adjacentAny;

        return absentList[0];
    }

    /// <summary>
    /// Estimates the anatomical bounding box <c>(X1, Y1, X2, Y2)</c> of an undetected tooth
    /// <paramref name="fdi"/> on the current panoramic radiograph via neighbor interpolation,
    /// quadrant extrapolation, opposing/contralateral arch symmetry, or a panoramic grid fallback.
    /// </summary>
    /// <param name="results">Current 32-tooth chart providing detected reference teeth.</param>
    /// <param name="resultsByFdi">O(1) FDI lookup dictionary for opposing/contralateral symmetry lookup.</param>
    /// <param name="fdi">Target absent FDI tooth code whose position is being estimated.</param>
    /// <param name="imageWidth">Natural radiograph width in pixels.</param>
    /// <param name="imageHeight">Natural radiograph height in pixels.</param>
    /// <returns>Estimated bounding box clamped inside <c>[0..imageWidth, 0..imageHeight]</c>.</returns>
    public static (float X1, float Y1, float X2, float Y2) EstimateAnatomicalToothBox(
        IReadOnlyList<ToothResult> results,
        IReadOnlyDictionary<string, ToothResult> resultsByFdi,
        string fdi,
        int imageWidth,
        int imageHeight)
    {
        char q = fdi[0];
        int targetRank = fdi[1] - '0';
        bool isUpper = q is '1' or '2';
        bool isRightSide = q is '1' or '4'; // Patient's right = viewer's left.
        float dir = isRightSide ? -1f : 1f; // Horizontal direction moving distally (rank 1 -> 8).

        var allGeom = results.Where(t => t.IsPresent && t.HasGeometry).ToList();
        float avgW = allGeom.Count > 0 ? allGeom.Average(t => t.X2 - t.X1) : imageWidth * 0.048f;
        float avgH = allGeom.Count > 0 ? allGeom.Average(t => t.Y2 - t.Y1) : imageHeight * 0.21f;

        // Estimate panoramic midline X from the gap between right-side and left-side detected teeth.
        var rightTeeth = allGeom.Where(t => t.Fdi[0] is '1' or '4').ToList();
        var leftTeeth = allGeom.Where(t => t.Fdi[0] is '2' or '3').ToList();
        float midX = rightTeeth.Count > 0 && leftTeeth.Count > 0
            ? (rightTeeth.Max(t => t.X2) + leftTeeth.Min(t => t.X1)) * 0.5f
            : (allGeom.Count >= 4 ? allGeom.Average(t => (t.X1 + t.X2) * 0.5f) : imageWidth * 0.5f);

        var sameQ = allGeom
            .Where(t => t.Fdi[0] == q)
            .Select(t => (
                Rank: t.Fdi[1] - '0',
                Cx: (t.X1 + t.X2) * 0.5f,
                Cy: (t.Y1 + t.Y2) * 0.5f,
                W: t.X2 - t.X1,
                H: t.Y2 - t.Y1))
            .OrderBy(t => t.Rank)
            .ToList();

        float cx, cy, w = avgW, h = avgH;

        if (sameQ.Count > 0)
        {
            var mesial = sameQ.Where(t => t.Rank < targetRank).OrderByDescending(t => t.Rank).FirstOrDefault();
            var distal = sameQ.Where(t => t.Rank > targetRank).OrderBy(t => t.Rank).FirstOrDefault();

            if (mesial.Rank > 0 && distal.Rank > 0)
            {
                // Case 1: Bounded on both sides -> linear interpolation between mesial and distal neighbors.
                float frac = (targetRank - mesial.Rank) / (float)(distal.Rank - mesial.Rank);
                cx = mesial.Cx + (distal.Cx - mesial.Cx) * frac;
                cy = mesial.Cy + (distal.Cy - mesial.Cy) * frac;
                w = (mesial.W + distal.W) * 0.5f;
                h = (mesial.H + distal.H) * 0.5f;
            }
            else
            {
                // Case 2: One-sided -> extrapolate along the quadrant's observed inter-tooth spacing.
                var anchor = mesial.Rank > 0 ? mesial : distal;
                float stepX = avgW * 0.92f;
                float stepY = 0f;
                if (sameQ.Count >= 2)
                {
                    var first = sameQ[0];
                    var last = sameQ[^1];
                    int span = last.Rank - first.Rank;
                    if (span > 0)
                    {
                        float rawStepX = MathF.Abs(last.Cx - first.Cx) / span;
                        stepX = Math.Clamp(rawStepX, avgW * 0.65f, avgW * 1.35f);
                        stepY = Math.Clamp((last.Cy - first.Cy) / span, -avgH * 0.12f, avgH * 0.12f);
                    }
                }

                int rankDelta = targetRank - anchor.Rank;
                cx = anchor.Cx + dir * stepX * rankDelta;
                cy = anchor.Cy + stepY * rankDelta;
                w = anchor.W;
                h = anchor.H;
            }
        }
        else
        {
            // Case 3: Quadrant is empty -> mirror opposing/contralateral tooth, else use panoramic grid.
            char opposingQ = q switch { '1' => '4', '4' => '1', '2' => '3', _ => '2' };
            char contraQ = q switch { '1' => '2', '2' => '1', '4' => '3', _ => '4' };

            var opposing = resultsByFdi.TryGetValue($"{opposingQ}{targetRank}", out var opp) && opp.IsPresent && opp.HasGeometry
                ? opp
                : null;
            var contra = resultsByFdi.TryGetValue($"{contraQ}{targetRank}", out var con) && con.IsPresent && con.HasGeometry
                ? con
                : null;

            var sameArch = allGeom.Where(t => (t.Fdi[0] is '1' or '2') == isUpper).ToList();

            cx = opposing is not null
                ? (opposing.X1 + opposing.X2) * 0.5f
                : contra is not null
                    ? midX + (midX - (contra.X1 + contra.X2) * 0.5f)
                    : midX + dir * imageWidth * (0.04f + (targetRank - 1) * 0.052f);

            cy = contra is not null
                ? (contra.Y1 + contra.Y2) * 0.5f
                : sameArch.Count > 0
                    ? sameArch.Average(t => (t.Y1 + t.Y2) * 0.5f)
                    : imageHeight * (isUpper ? 0.38f : 0.64f);
        }

        float halfW = MathF.Max(10f, w * 0.5f);
        float halfH = MathF.Max(10f, h * 0.5f);
        cx = Math.Clamp(cx, halfW, imageWidth - halfW);
        cy = Math.Clamp(cy, halfH, imageHeight - halfH);

        return (cx - halfW, cy - halfH, cx + halfW, cy + halfH);
    }

    /// <summary>
    /// Computes the dynamic zoom scale factor for a target bounding box.
    /// Uses wider framing (<c>2.0x..3.2x</c>) during contour tracing than during inspection (<c>2.2x..4.0x</c>).
    /// </summary>
    public static float ComputeBoxZoomScale(
        (float X1, float Y1, float X2, float Y2) box,
        int imageWidth,
        int imageHeight,
        bool forDrawing)
    {
        if (imageWidth <= 0 || imageHeight <= 0) return 1f;
        float bw = MathF.Max(1f, box.X2 - box.X1) / imageWidth;
        float bh = MathF.Max(1f, box.Y2 - box.Y1) / imageHeight;

        if (forDrawing)
        {
            float drawScaleH = 0.40f / MathF.Max(bh, 0.06f);
            float drawScaleW = 0.28f / MathF.Max(bw, 0.03f);
            return Math.Clamp(MathF.Min(drawScaleH, drawScaleW), 2.0f, 3.2f);
        }

        float scaleH = 0.50f / MathF.Max(bh, 0.06f);
        float scaleW = 0.35f / MathF.Max(bw, 0.03f);
        return Math.Clamp(MathF.Min(scaleH, scaleW), 2.2f, 4.0f);
    }

    /// <summary>
    /// Computes the CSS <c>scale()</c> factor and edge-clamped <c>translate(tx%, ty%)</c> percentages
    /// required to center <paramref name="box"/> inside the radiograph stage without revealing blank borders.
    /// </summary>
    /// <param name="box">Target tooth bounding box in native radiograph pixel coordinates.</param>
    /// <param name="imageWidth">Natural radiograph width in pixels.</param>
    /// <param name="imageHeight">Natural radiograph height in pixels.</param>
    /// <param name="forDrawing">True when framing for contour drawing (wider margin, even vertical center).</param>
    /// <returns>Tuple of zoom scale factor and clamped horizontal/vertical CSS translate percentages.</returns>
    public static (float Scale, float TxPercent, float TyPercent) ComputeZoomPan(
        (float X1, float Y1, float X2, float Y2) box,
        int imageWidth,
        int imageHeight,
        bool forDrawing)
    {
        float scale = ComputeBoxZoomScale(box, imageWidth, imageHeight, forDrawing);
        float nx = ((box.X1 + box.X2) * 0.5f) / imageWidth;
        // Bias slightly toward the crown/badge when inspecting; center evenly when tracing.
        float ny = forDrawing
            ? ((box.Y1 + box.Y2) * 0.5f) / imageHeight
            : (box.Y1 * 0.54f + box.Y2 * 0.46f) / imageHeight;

        float maxPan = (0.5f - (0.5f / scale)) * 100f;
        float tx = Math.Clamp((0.5f - nx) * 100f, -maxPan, maxPan);
        float ty = Math.Clamp((0.5f - ny) * 100f, -maxPan, maxPan);

        return (scale, tx, ty);
    }
}
