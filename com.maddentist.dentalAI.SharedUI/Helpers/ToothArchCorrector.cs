using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Tier 3 anatomical post-processor for panoramic FDI tooth detections (<c>11..48</c>).
/// Applies conservative geometric constraints without perturbing already-valid detections:
/// <list type="number">
///   <item>
///     <b>Duplicate-FDI collision rescue:</b> When two physically distinct teeth (low box IoU)
///     receive the same FDI label, rescues the secondary tooth into its anatomically adjacent
///     vacant FDI slot (including across the midline <c>11 ↔ 21</c>, <c>41 ↔ 31</c>) instead of
///     silently dropping it.
///   </item>
///   <item>
///     <b>Adjacent swap repair:</b> Fixes unmistakable horizontal left-to-right label inversions
///     between adjacent teeth within the same quadrant (e.g., <c>24</c> placed distal to <c>25</c>),
///     while preserving vertically displaced ectopic or impacted teeth via a vertical-alignment guard.
///   </item>
/// </list>
/// </summary>
public static class ToothArchCorrector
{
    /// <summary>Canonical 32 permanent FDI codes aligned with YOLO class indices <c>0..31</c>.</summary>
    private static readonly string[] FdiClasses =
    [
        "11", "12", "13", "14", "15", "16", "17", "18",
        "21", "22", "23", "24", "25", "26", "27", "28",
        "31", "32", "33", "34", "35", "36", "37", "38",
        "41", "42", "43", "44", "45", "46", "47", "48"
    ];

    /// <summary>
    /// Viewer left-to-right arch ordering for each jaw quadrant on a standard panoramic radiograph:
    /// patient's right (Q1, Q4) runs posterior-to-midline; patient's left (Q2, Q3) runs midline-to-posterior.
    /// </summary>
    private static readonly string[][] ArchOrderByQuadrant =
    [
        ["18", "17", "16", "15", "14", "13", "12", "11"], // Q1: Upper Right (viewer left)
        ["21", "22", "23", "24", "25", "26", "27", "28"], // Q2: Upper Left  (viewer right)
        ["48", "47", "46", "45", "44", "43", "42", "41"], // Q4: Lower Right (viewer left)
        ["31", "32", "33", "34", "35", "36", "37", "38"]  // Q3: Lower Left  (viewer right)
    ];

    /// <summary>Full upper arch ordered left-to-right across the midline (used for midline collision rescue).</summary>
    private static readonly string[] UpperArchOrder =
    [
        "18", "17", "16", "15", "14", "13", "12", "11",
        "21", "22", "23", "24", "25", "26", "27", "28"
    ];

    /// <summary>Full lower arch ordered left-to-right across the midline (used for midline collision rescue).</summary>
    private static readonly string[] LowerArchOrder =
    [
        "48", "47", "46", "45", "44", "43", "42", "41",
        "31", "32", "33", "34", "35", "36", "37", "38"
    ];

    /// <summary>Maximum IoU between two boxes to be treated as physically distinct teeth during collision rescue.</summary>
    private const float DistinctToothMaxIoU = 0.30f;

    /// <summary>Minimum detection confidence required before rescuing a secondary duplicate-FDI tooth.</summary>
    private const float MinRescueConfidence = 0.35f;

    /// <summary>Minimum horizontal inversion gap (fraction of average tooth width) required to swap adjacent labels.</summary>
    private const float MinSwapGapRatio = 0.20f;

    /// <summary>Maximum vertical centroid offset (fraction of average tooth height) permitted for adjacent swap repair.</summary>
    private const float MaxSwapVerticalOffsetRatio = 0.65f;

    /// <summary>Maximum horizontal overlap tolerance (fraction of average tooth width) allowed during monotonic slot checks.</summary>
    private const float MonotonicToleranceRatio = 0.15f;

    /// <summary>
    /// Deduplicates raw FDI tooth detections and applies conservative anatomical arch-consistency
    /// corrections (distinct duplicate collision rescue + adjacent inversion repair).
    /// </summary>
    /// <param name="rawTeeth">Raw detections returned by <c>teeth_fdi_seg.onnx</c>.</param>
    /// <returns>Dictionary mapping each assigned FDI code (<c>"11".."48"</c>) to its resolved <see cref="Detection"/>.</returns>
    public static Dictionary<string, Detection> CorrectAndDeduplicate(IReadOnlyList<Detection> rawTeeth)
    {
        var assigned = new Dictionary<string, Detection>(StringComparer.Ordinal);
        if (rawTeeth is null || rawTeeth.Count == 0)
        {
            return assigned;
        }

        // Step 1: Filter to valid 32-class FDI detections sorted highest confidence first.
        var validSorted = rawTeeth
            .Where(t => t.ClassId >= 0 && t.ClassId < FdiClasses.Length)
            .OrderByDescending(t => t.Score)
            .ToList();

        if (validSorted.Count == 0)
        {
            return assigned;
        }

        float avgWidth = validSorted.Average(t => MathF.Max(1f, t.X2 - t.X1));
        float avgHeight = validSorted.Average(t => MathF.Max(1f, t.Y2 - t.Y1));
        var orphanCollisions = new List<(string PredictedFdi, Detection Det)>();

        // Step 2: Claim primary slots by highest confidence; collect physically distinct duplicate collisions.
        foreach (var det in validSorted)
        {
            var fdi = FdiClasses[det.ClassId];
            if (!assigned.ContainsKey(fdi))
            {
                assigned[fdi] = det;
                continue;
            }

            if (det.Score >= MinRescueConfidence && !OverlapsAny(det, assigned.Values, DistinctToothMaxIoU))
            {
                orphanCollisions.Add((fdi, det));
            }
        }

        // Step 3: Rescue distinct duplicate-FDI teeth into anatomically adjacent vacant slots.
        float monotonicTolerance = avgWidth * MonotonicToleranceRatio;
        foreach (var (predictedFdi, orphan) in orphanCollisions)
        {
            if (OverlapsAny(orphan, assigned.Values, DistinctToothMaxIoU))
            {
                continue;
            }

            var incumbent = assigned[predictedFdi];
            var candidateSlot = FindAdjacentVacantSlot(predictedFdi, incumbent, orphan, assigned, monotonicTolerance, avgHeight);
            if (candidateSlot is not null)
            {
                assigned[candidateSlot] = orphan;
            }
        }

        // Step 4: Repair unmistakable adjacent rank inversions within each quadrant.
        RepairAdjacentSwaps(assigned, avgWidth, avgHeight);

        return assigned;
    }

    /// <summary>
    /// Resolves whether a distinct duplicate-FDI tooth can be cleanly placed into the immediate
    /// vacant neighbor slot (left or right along the full jaw arch) relative to the incumbent tooth.
    /// </summary>
    private static string? FindAdjacentVacantSlot(
        string predictedFdi,
        Detection incumbent,
        Detection orphan,
        Dictionary<string, Detection> assigned,
        float monotonicTolerance,
        float avgHeight)
    {
        bool isUpper = predictedFdi[0] is '1' or '2';
        var arch = isUpper ? UpperArchOrder : LowerArchOrder;
        int incumbentIdx = Array.IndexOf(arch, predictedFdi);
        if (incumbentIdx < 0) return null;

        float incCx = CenterX(incumbent);
        float orphCx = CenterX(orphan);

        // Determine whether the orphan lies strictly to the viewer's left (-1) or right (+1) of the incumbent.
        int dir = orphCx < incCx ? -1 : 1;
        int neighborIdx = incumbentIdx + dir;
        if (neighborIdx < 0 || neighborIdx >= arch.Length) return null;

        var targetFdi = arch[neighborIdx];
        if (assigned.ContainsKey(targetFdi)) return null;

        // Verify the orphan sits in a plausible vertical band for the same jaw arch.
        float orphCy = CenterY(orphan);
        float incCy = CenterY(incumbent);
        if (MathF.Abs(orphCy - incCy) > avgHeight * 1.15f) return null;

        // Verify monotonic left-to-right ordering against all already-assigned teeth in the same jaw arch.
        for (int i = 0; i < arch.Length; i++)
        {
            if (i == neighborIdx || !assigned.TryGetValue(arch[i], out var peer)) continue;
            float peerCx = CenterX(peer);
            if (i < neighborIdx && peerCx > orphCx + monotonicTolerance) return null;
            if (i > neighborIdx && peerCx < orphCx - monotonicTolerance) return null;
        }

        return targetFdi;
    }

    /// <summary>
    /// Repairs unmistakable horizontal inversions between adjacent ranks inside each quadrant while
    /// guarding against vertically displaced ectopic/impacted teeth and avoiding neighbor ripple swaps.
    /// </summary>
    private static void RepairAdjacentSwaps(
        Dictionary<string, Detection> assigned,
        float avgWidth,
        float avgHeight)
    {
        float minSwapGap = avgWidth * MinSwapGapRatio;
        float maxVertOffset = avgHeight * MaxSwapVerticalOffsetRatio;

        foreach (var quadOrder in ArchOrderByQuadrant)
        {
            for (int i = 0; i < quadOrder.Length - 1; i++)
            {
                var leftFdi = quadOrder[i];
                var rightFdi = quadOrder[i + 1];

                if (!assigned.TryGetValue(leftFdi, out var detLeft)
                    || !assigned.TryGetValue(rightFdi, out var detRight))
                {
                    continue;
                }

                float cxLeft = CenterX(detLeft);
                float cxRight = CenterX(detRight);

                // Only intervene when leftFdi is unmistakably to the RIGHT of rightFdi horizontally.
                if (cxLeft <= cxRight + minSwapGap)
                {
                    continue;
                }

                // Clinical guard: never swap teeth with large vertical separation (e.g., high impacted canine).
                if (MathF.Abs(CenterY(detLeft) - CenterY(detRight)) > maxVertOffset)
                {
                    continue;
                }

                // Ensure the swap stays consistent with immediate flanking neighbors if present.
                if (i > 0 && assigned.TryGetValue(quadOrder[i - 1], out var prevDet)
                    && CenterX(prevDet) > cxRight + minSwapGap)
                {
                    continue;
                }
                if (i + 2 < quadOrder.Length && assigned.TryGetValue(quadOrder[i + 2], out var nextDet)
                    && CenterX(nextDet) < cxLeft - minSwapGap)
                {
                    continue;
                }

                // Swap labels so the physically leftmost tooth takes leftFdi and rightmost takes rightFdi.
                assigned[leftFdi] = detRight;
                assigned[rightFdi] = detLeft;
            }
        }
    }

    /// <summary>Returns true if <paramref name="candidate"/> overlaps any detection in <paramref name="existing"/> at or above <paramref name="maxIoU"/>.</summary>
    private static bool OverlapsAny(Detection candidate, IEnumerable<Detection> existing, float maxIoU) =>
        existing.Any(other => DentalInferenceService.ComputeIoU(candidate, other) >= maxIoU);

    /// <summary>Computes horizontal bounding-box center in image pixels.</summary>
    private static float CenterX(Detection d) => (d.X1 + d.X2) * 0.5f;

    /// <summary>Computes vertical bounding-box center in image pixels.</summary>
    private static float CenterY(Detection d) => (d.Y1 + d.Y2) * 0.5f;
}
