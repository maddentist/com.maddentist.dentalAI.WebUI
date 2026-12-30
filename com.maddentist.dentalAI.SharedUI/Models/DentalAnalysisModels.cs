namespace com.maddentist.dentalAI.SharedUI.Models;

public enum PathologyKind
{
    Impacted = 0,
    Caries = 1,
    PeriapicalLesion = 2,
    DeepCaries = 3
}

public sealed record ToothPathology(
    PathologyKind Kind,
    string Name,
    float Score,
    bool IsManual = false);

public sealed record ImageDimensions(
    int Width,
    int Height,
    string? ContentHash = null,
    string? FileName = null);

public sealed record Point2D(float X, float Y);

public sealed record Detection(
    int ClassId,
    float Score,
    float X1,
    float Y1,
    float X2,
    float Y2,
    List<Point2D> Polygon
);

public sealed record ToothResult(
    string Fdi,
    string Status,
    bool IsPresent,
    bool IsSound,
    float ToothScore,
    float X1,
    float Y1,
    float X2,
    float Y2,
    List<Point2D> Polygon,
    IReadOnlyList<ToothPathology> Pathologies,
    bool IsModified = false,
    bool IsManualContour = false
)
{
    public bool HasGeometry => X2 > X1 && Y2 > Y1;
}

public sealed record RadiographRecord(
    string ImageHash,
    string? FileName,
    int ImageWidth,
    int ImageHeight,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ToothResult> OriginalResults,
    IReadOnlyList<ToothResult> Results,
    string? SourcePath = null
);

public sealed record RadiographRecordSummary(
    string ImageHash,
    string? FileName,
    int ModifiedToothCount,
    DateTimeOffset UpdatedAt
);
