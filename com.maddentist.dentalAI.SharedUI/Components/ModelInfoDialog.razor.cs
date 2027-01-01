using System.Globalization;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Material 3 modal dialog presenting DentalAI's synced ONNX training version, training date,
/// validation scores, and plain-language clinical explanations for both the FDI tooth model
/// and the dental pathology model.
/// </summary>
public partial class ModelInfoDialog
{
    /// <summary>Controls whether the modal dialog is visible.</summary>
    [Parameter]
    public bool IsOpen { get; set; }

    /// <summary>Loaded model metadata and evaluation reports from <c>wwwroot/models/</c>.</summary>
    [Parameter]
    public ModelBundleInfo? ModelInfo { get; set; }

    /// <summary>Callback invoked when the user dismisses the dialog via Close, scrim click, or Escape.</summary>
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>Dismisses the dialog by invoking <see cref="OnClose"/>.</summary>
    private Task CloseAsync() => OnClose.InvokeAsync();

    /// <summary>Closes the dialog when the user presses Escape.</summary>
    private Task OnDialogKeyDown(KeyboardEventArgs e) =>
        string.Equals(e.Key, "Escape", StringComparison.Ordinal) ? CloseAsync() : Task.CompletedTask;

    /// <summary>Returns the localized label for a <see cref="ModelQualityRating"/> badge.</summary>
    private string GetRatingLabel(ModelQualityRating rating) => rating switch
    {
        ModelQualityRating.Excellent => L["ModelInfo_RatingExcellent"],
        ModelQualityRating.Strong => L["ModelInfo_RatingStrong"],
        ModelQualityRating.Moderate => L["ModelInfo_RatingModerate"],
        _ => L["ModelInfo_RatingLimited"]
    };

    /// <summary>Returns the CSS modifier class matching a <see cref="ModelQualityRating"/> tier.</summary>
    private static string GetRatingCssClass(ModelQualityRating rating) => rating switch
    {
        ModelQualityRating.Excellent => "rating-excellent",
        ModelQualityRating.Strong => "rating-strong",
        ModelQualityRating.Moderate => "rating-moderate",
        _ => "rating-limited"
    };

    /// <summary>Translates a canonical English DENTEX pathology name into the active UI language.</summary>
    private string LocalizePathologyName(string canonicalName) => canonicalName switch
    {
        DentalTaxonomyConstants.Impacted => L["Pathology_Impacted"],
        DentalTaxonomyConstants.Caries => L["Pathology_Caries"],
        DentalTaxonomyConstants.PeriapicalLesion => L["Pathology_PeriapicalLesion"],
        DentalTaxonomyConstants.DeepCaries => L["Pathology_DeepCaries"],
        _ => canonicalName
    };

    /// <summary>Returns the semantic pathology bar color class matching the radiograph overlay legend.</summary>
    private static string GetPathologyBarCssClass(string canonicalName) => canonicalName switch
    {
        DentalTaxonomyConstants.Impacted => "bar-impacted",
        DentalTaxonomyConstants.Caries => "bar-caries",
        DentalTaxonomyConstants.PeriapicalLesion => "bar-periapical",
        DentalTaxonomyConstants.DeepCaries => "bar-deep-caries",
        _ => "bar-default"
    };

    /// <summary>Formats a ratio in <c>[0, 1]</c> as a one-decimal percentage using the active culture.</summary>
    private static string FormatPercent(double ratio) =>
        Math.Clamp(ratio, 0.0, 1.0).ToString("P1", CultureInfo.CurrentCulture);

    /// <summary>Formats a ratio in <c>[0, 1]</c> as a whole-number percentage using the active culture.</summary>
    private static string FormatWholePercent(double ratio) =>
        Math.Clamp(ratio, 0.0, 1.0).ToString("P0", CultureInfo.CurrentCulture);
}
