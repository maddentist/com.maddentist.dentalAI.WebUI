using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Pure, stateless clinical editing and diffing operations for the 32-tooth FDI dental chart.
/// Extracted from <c>Home.razor.cs</c> so Editor Mode mutations (FDI reassignment/swap,
/// presence toggling, pathology overrides, manual contour bounding-box derivation, and baseline
/// modification diffing) are isolated, deterministic, and directly unit-testable.
/// </summary>
public static class DentalChartEditor
{
    /// <summary>
    /// Toggles a tooth slot between Present and Absent.
    /// Restores baseline AI geometry when re-enabling a tooth that existed in <paramref name="originalByFdi"/>,
    /// or creates a chart-only Present/Sound tooth when marking an originally absent slot Present.
    /// </summary>
    /// <param name="currentResults">Current 32-tooth chart state before this edit.</param>
    /// <param name="originalByFdi">Baseline AI inference lookup indexed by FDI code for diffing and geometry restoration.</param>
    /// <param name="fdi">Target FDI tooth code to toggle.</param>
    /// <param name="makePresent">True to mark the tooth Present; false to mark it Absent.</param>
    /// <returns>New 32-tooth list with updated presence and recomputed <see cref="ToothResult.IsModified"/> flags.</returns>
    public static List<ToothResult> TogglePresent(
        IReadOnlyList<ToothResult> currentResults,
        IReadOnlyDictionary<string, ToothResult> originalByFdi,
        string fdi,
        bool makePresent)
    {
        var current = currentResults.FirstOrDefault(t => t.Fdi == fdi);
        if (current is null || current.IsPresent == makePresent)
        {
            return [.. currentResults];
        }

        ToothResult updated;
        if (!makePresent)
        {
            updated = CreateAbsentTooth(current.Fdi);
        }
        else if (originalByFdi.TryGetValue(current.Fdi, out var orig) && orig.IsPresent)
        {
            updated = orig with { Pathologies = [], IsSound = true, Status = "Sound" };
        }
        else
        {
            updated = new ToothResult(
                Fdi: current.Fdi,
                Status: "Sound",
                IsPresent: true,
                IsSound: true,
                ToothScore: 1f,
                X1: 0f, Y1: 0f, X2: 0f, Y2: 0f,
                Polygon: [],
                Pathologies: []);
        }

        return ReplaceAndDiff(currentResults, originalByFdi, updated);
    }

    /// <summary>
    /// Adds or removes a <see cref="PathologyKind"/> on a Present tooth.
    /// When re-enabling a pathology originally detected by AI on the same geometry, restores its
    /// original AI confidence score; otherwise marks the addition with <c>IsManual = true</c>.
    /// </summary>
    /// <param name="currentResults">Current 32-tooth chart state before this edit.</param>
    /// <param name="originalByFdi">Baseline AI inference lookup indexed by FDI code.</param>
    /// <param name="fdi">Target Present FDI tooth code.</param>
    /// <param name="kind">Pathology category to toggle on or off.</param>
    /// <returns>New 32-tooth list with updated pathologies, soundness, status, and modification flags.</returns>
    public static List<ToothResult> TogglePathology(
        IReadOnlyList<ToothResult> currentResults,
        IReadOnlyDictionary<string, ToothResult> originalByFdi,
        string fdi,
        PathologyKind kind)
    {
        var current = currentResults.FirstOrDefault(t => t.Fdi == fdi);
        if (current is null || !current.IsPresent)
        {
            return [.. currentResults];
        }

        var nextPathologies = current.Pathologies.ToList();
        var existingIdx = nextPathologies.FindIndex(p => p.Kind == kind);

        if (existingIdx >= 0)
        {
            nextPathologies.RemoveAt(existingIdx);
        }
        else
        {
            var origPath = originalByFdi.TryGetValue(current.Fdi, out var orig)
                && SameGeometry(current, orig)
                ? orig.Pathologies.FirstOrDefault(p => p.Kind == kind)
                : null;

            nextPathologies.Add(origPath ?? new ToothPathology(
                Kind: kind,
                Name: GetDefaultPathologyName(kind),
                Score: 1.0f,
                IsManual: true));
        }

        bool isSound = nextPathologies.Count == 0;
        var updated = current with
        {
            IsSound = isSound,
            Status = BuildNeutralStatus(nextPathologies),
            Pathologies = nextPathologies
        };

        return ReplaceAndDiff(currentResults, originalByFdi, updated);
    }

    /// <summary>
    /// Moves a Present tooth's geometry, confidence, and pathologies from <paramref name="sourceFdi"/>
    /// to <paramref name="targetFdi"/>. If <paramref name="targetFdi"/> is already Present, both teeth
    /// are cleanly swapped; otherwise <paramref name="sourceFdi"/> becomes Absent.
    /// </summary>
    /// <param name="currentResults">Current 32-tooth chart state before reassignment.</param>
    /// <param name="originalByFdi">Baseline AI inference lookup indexed by FDI code.</param>
    /// <param name="sourceFdi">Current FDI slot of the Present tooth being reassigned.</param>
    /// <param name="targetFdi">Destination FDI slot.</param>
    /// <returns>New 32-tooth list with updated FDI assignments and recomputed modification flags.</returns>
    public static List<ToothResult> ReassignFdi(
        IReadOnlyList<ToothResult> currentResults,
        IReadOnlyDictionary<string, ToothResult> originalByFdi,
        string sourceFdi,
        string targetFdi)
    {
        if (string.IsNullOrWhiteSpace(sourceFdi)
            || string.IsNullOrWhiteSpace(targetFdi)
            || string.Equals(sourceFdi, targetFdi, StringComparison.Ordinal))
        {
            return [.. currentResults];
        }

        var source = currentResults.FirstOrDefault(t => t.Fdi == sourceFdi);
        var target = currentResults.FirstOrDefault(t => t.Fdi == targetFdi);
        if (source is null || !source.IsPresent || target is null)
        {
            return [.. currentResults];
        }

        var movedToTarget = source with { Fdi = targetFdi };
        var placedAtSource = target.IsPresent
            ? target with { Fdi = sourceFdi }
            : CreateAbsentTooth(sourceFdi);

        var updatedList = currentResults
            .Select(t => t.Fdi == sourceFdi
                ? placedAtSource
                : t.Fdi == targetFdi
                    ? movedToTarget
                    : t)
            .ToList();

        return RecomputeModifiedFlags(updatedList, originalByFdi);
    }

    /// <summary>
    /// Clamps a manually traced contour to image bounds, derives its axis-aligned bounding box
    /// (<c>X1..Y2</c>), preserves existing pathologies if redrawing a Present tooth (or starts Sound
    /// for a newly added tooth), and applies it to <paramref name="targetFdi"/>.
    /// </summary>
    /// <param name="currentResults">Current 32-tooth chart state.</param>
    /// <param name="originalByFdi">Baseline AI inference lookup indexed by FDI code.</param>
    /// <param name="targetFdi">Target FDI slot receiving the traced contour.</param>
    /// <param name="rawPoints">Polygon vertices in native radiograph pixel coordinates.</param>
    /// <param name="imageWidth">Natural radiograph width in pixels (upper X clamp bound).</param>
    /// <param name="imageHeight">Natural radiograph height in pixels (upper Y clamp bound).</param>
    /// <returns>Updated 32-tooth list, or <c>null</c> if the polygon has fewer than 3 vertices or a degenerate (&lt; 4px) box.</returns>
    public static List<ToothResult>? ApplyManualContour(
        IReadOnlyList<ToothResult> currentResults,
        IReadOnlyDictionary<string, ToothResult> originalByFdi,
        string targetFdi,
        IReadOnlyList<Point2D> rawPoints,
        int imageWidth,
        int imageHeight)
    {
        if (rawPoints.Count < 3 || imageWidth <= 0 || imageHeight <= 0)
        {
            return null;
        }

        var existing = currentResults.FirstOrDefault(t => t.Fdi == targetFdi);
        if (existing is null)
        {
            return null;
        }

        // Step 1: Clamp every vertex to valid native radiograph image coordinates.
        var polygon = rawPoints
            .Select(p => new Point2D(
                Math.Clamp(p.X, 0f, imageWidth),
                Math.Clamp(p.Y, 0f, imageHeight)))
            .ToList();

        // Step 2: Derive axis-aligned bounding box from polygon extremes and reject micro-polygons.
        float x1 = polygon.Min(p => p.X);
        float y1 = polygon.Min(p => p.Y);
        float x2 = polygon.Max(p => p.X);
        float y2 = polygon.Max(p => p.Y);
        if (x2 - x1 < 4f || y2 - y1 < 4f)
        {
            return null;
        }

        // Step 3: Keep pathologies on redraw of an existing tooth; newly added teeth start Sound.
        IReadOnlyList<ToothPathology> pathologies = existing.IsPresent ? existing.Pathologies : [];
        bool isSound = pathologies.Count == 0;

        var updated = new ToothResult(
            Fdi: targetFdi,
            Status: BuildNeutralStatus(pathologies),
            IsPresent: true,
            IsSound: isSound,
            ToothScore: 1f,
            X1: x1,
            Y1: y1,
            X2: x2,
            Y2: y2,
            Polygon: polygon,
            Pathologies: pathologies,
            IsModified: true,
            IsManualContour: true);

        return ReplaceAndDiff(currentResults, originalByFdi, updated);
    }

    /// <summary>
    /// Reverts a single FDI slot back to its unmodified baseline state from <paramref name="originalByFdi"/>.
    /// </summary>
    public static List<ToothResult> ResetTooth(
        IReadOnlyList<ToothResult> currentResults,
        IReadOnlyDictionary<string, ToothResult> originalByFdi,
        string fdi)
    {
        if (!originalByFdi.TryGetValue(fdi, out var orig))
        {
            return [.. currentResults];
        }

        return ReplaceAndDiff(currentResults, originalByFdi, orig with { IsModified = false });
    }

    /// <summary>
    /// Recomputes <see cref="ToothResult.IsModified"/> for every tooth by comparing against
    /// <paramref name="originalByFdi"/>, so manually undoing an edit clears its Modified flag automatically.
    /// </summary>
    public static List<ToothResult> RecomputeModifiedFlags(
        IReadOnlyList<ToothResult> items,
        IReadOnlyDictionary<string, ToothResult> originalByFdi)
    {
        var list = new List<ToothResult>(items.Count);
        foreach (var item in items)
        {
            bool modified = originalByFdi.TryGetValue(item.Fdi, out var orig)
                ? IsToothModified(item, orig)
                : item.IsModified;
            list.Add(item with { IsModified = modified });
        }
        return list;
    }

    /// <summary>
    /// Returns true if presence, geometry/contour, or the set of associated pathology kinds differs
    /// between <paramref name="current"/> and <paramref name="original"/>.
    /// </summary>
    public static bool IsToothModified(ToothResult current, ToothResult original)
    {
        if (current.IsPresent != original.IsPresent) return true;
        if (!current.IsPresent) return false;
        if (!SameGeometry(current, original)) return true;

        var currentKinds = current.Pathologies.Select(p => p.Kind).ToHashSet();
        var originalKinds = original.Pathologies.Select(p => p.Kind).ToHashSet();
        return !currentKinds.SetEquals(originalKinds);
    }

    /// <summary>
    /// Compares manual-contour origin, bounding-box extents (within 0.5px), and contour vertex count.
    /// </summary>
    public static bool SameGeometry(ToothResult a, ToothResult b) =>
        a.IsManualContour == b.IsManualContour
        && MathF.Abs(a.X1 - b.X1) < 0.5f
        && MathF.Abs(a.Y1 - b.Y1) < 0.5f
        && MathF.Abs(a.X2 - b.X2) < 0.5f
        && MathF.Abs(a.Y2 - b.Y2) < 0.5f
        && a.Polygon.Count == b.Polygon.Count;

    /// <summary>Constructs an empty Absent <see cref="ToothResult"/> for the given FDI code.</summary>
    public static ToothResult CreateAbsentTooth(string fdi) => new(
        Fdi: fdi,
        Status: "Absent",
        IsPresent: false,
        IsSound: false,
        ToothScore: 0f,
        X1: 0f, Y1: 0f, X2: 0f, Y2: 0f,
        Polygon: [],
        Pathologies: []);

    /// <summary>Maps a <see cref="PathologyKind"/> to its neutral English serialization name.</summary>
    public static string GetDefaultPathologyName(PathologyKind kind) => kind switch
    {
        PathologyKind.Impacted => "Impacted",
        PathologyKind.Caries => "Caries",
        PathologyKind.PeriapicalLesion => "Periapical Lesion",
        PathologyKind.DeepCaries => "Deep Caries",
        _ => kind.ToString()
    };

    /// <summary>Formats the neutral English <see cref="ToothResult.Status"/> summary from pathologies.</summary>
    public static string BuildNeutralStatus(IReadOnlyList<ToothPathology> pathologies) =>
        pathologies.Count == 0
            ? "Sound"
            : string.Join(", ", pathologies.Select(p => p.IsManual ? p.Name : $"{p.Name} ({p.Score:P0})"));

    /// <summary>Replaces a single FDI entry and recomputes all modification diff flags.</summary>
    private static List<ToothResult> ReplaceAndDiff(
        IReadOnlyList<ToothResult> currentResults,
        IReadOnlyDictionary<string, ToothResult> originalByFdi,
        ToothResult updated)
    {
        var updatedList = currentResults
            .Select(t => t.Fdi == updated.Fdi ? updated : t)
            .ToList();
        return RecomputeModifiedFlags(updatedList, originalByFdi);
    }
}
