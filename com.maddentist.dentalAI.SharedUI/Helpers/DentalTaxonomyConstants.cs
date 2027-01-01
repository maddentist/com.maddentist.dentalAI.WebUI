using System.Collections.Immutable;
using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Shared canonical ISO 3950 (FDI) permanent tooth labels and DENTEX pathology class names
/// aligned 1:1 with the exported ONNX models (<c>teeth_fdi_seg.onnx</c>, <c>disease_crop_cls.onnx</c>,
/// and <c>disease_seg.onnx</c>).
/// </summary>
public static class DentalTaxonomyConstants
{
    /// <summary>Canonical English label for an impacted tooth (model class index <c>0</c>).</summary>
    public const string Impacted = "Impacted";

    /// <summary>Canonical English label for dental caries (model class index <c>1</c>).</summary>
    public const string Caries = "Caries";

    /// <summary>Canonical English label for a periapical lesion (model class index <c>2</c>).</summary>
    public const string PeriapicalLesion = "Periapical Lesion";

    /// <summary>Canonical English label for deep caries (model class index <c>3</c>).</summary>
    public const string DeepCaries = "Deep Caries";

    /// <summary>
    /// Ordered 32 permanent FDI tooth codes matching class indices <c>0..31</c> exported by <c>teeth_fdi_seg.onnx</c>.
    /// </summary>
    public static readonly ImmutableArray<string> FdiClasses =
    [
        "11", "12", "13", "14", "15", "16", "17", "18",
        "21", "22", "23", "24", "25", "26", "27", "28",
        "31", "32", "33", "34", "35", "36", "37", "38",
        "41", "42", "43", "44", "45", "46", "47", "48"
    ];

    /// <summary>Upper right quadrant (Q1) ordered from midline to posterior (<c>11..18</c>).</summary>
    public static readonly ImmutableArray<string> UpperRightFromMidline =
        ["11", "12", "13", "14", "15", "16", "17", "18"];

    /// <summary>Upper left quadrant (Q2) ordered from midline to posterior (<c>21..28</c>).</summary>
    public static readonly ImmutableArray<string> UpperLeftFromMidline =
        ["21", "22", "23", "24", "25", "26", "27", "28"];

    /// <summary>Lower left quadrant (Q3) ordered from midline to posterior (<c>31..38</c>).</summary>
    public static readonly ImmutableArray<string> LowerLeftFromMidline =
        ["31", "32", "33", "34", "35", "36", "37", "38"];

    /// <summary>Lower right quadrant (Q4) ordered from midline to posterior (<c>41..48</c>).</summary>
    public static readonly ImmutableArray<string> LowerRightFromMidline =
        ["41", "42", "43", "44", "45", "46", "47", "48"];

    /// <summary>
    /// Canonical English pathology names matching class indices <c>0..3</c> exported by the pathology models
    /// and aligned 1:1 with <see cref="PathologyKind"/>.
    /// </summary>
    public static readonly ImmutableArray<string> DiseaseClasses =
        [Impacted, Caries, PeriapicalLesion, DeepCaries];

    /// <summary>Maps a <see cref="PathologyKind"/> value to its canonical neutral English label.</summary>
    /// <param name="kind">DentalAI pathology category.</param>
    /// <returns>Neutral English label matching the exported model class name.</returns>
    public static string GetPathologyName(PathologyKind kind) => kind switch
    {
        PathologyKind.Impacted => Impacted,
        PathologyKind.Caries => Caries,
        PathologyKind.PeriapicalLesion => PeriapicalLesion,
        PathologyKind.DeepCaries => DeepCaries,
        _ => kind.ToString()
    };
}
