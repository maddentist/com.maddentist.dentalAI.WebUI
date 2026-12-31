using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Describes a selectable UI language exposed in the top-bar language switcher.
/// </summary>
/// <param name="Code">Two-letter ISO 639-1 culture code matching the satellite <c>.resx</c> suffix (e.g., <c>"en"</c>, <c>"fr"</c>).</param>
/// <param name="ShortLabel">Compact uppercase badge label shown inside the segmented button (e.g., <c>"EN"</c>, <c>"FR"</c>).</param>
/// <param name="NativeName">Autonym shown in tooltips (e.g., <c>"English"</c>, <c>"Français"</c>).</param>
public sealed record LanguageOption(string Code, string ShortLabel, string NativeName);

/// <summary>
/// Provides runtime localization backed by compiled <c>.resx</c> resource assemblies
/// (<c>Resources/Strings.resx</c> and culture-specific satellite assemblies) with live switching.
/// </summary>
public interface ILocalizationService
{
    /// <summary>
    /// Currently active two-letter ISO language code (e.g., <c>"en"</c> or <c>"fr"</c>).
    /// </summary>
    string CurrentLanguage { get; }

    /// <summary>
    /// All languages supported by the application for rendering the language switcher.
    /// </summary>
    IReadOnlyList<LanguageOption> SupportedLanguages { get; }

    /// <summary>
    /// Raised whenever the active language changes so subscribed Blazor components re-render immediately.
    /// </summary>
    event Action? LanguageChanged;

    /// <summary>
    /// Resolves a localized string by its <c>&lt;Context&gt;_&lt;SimplifiedEnglishOriginal&gt;</c> resource key.
    /// Falls back to the key itself if missing.
    /// </summary>
    /// <param name="key">Resource key defined in <c>Strings.resx</c>.</param>
    string this[string key] { get; }

    /// <summary>
    /// Resolves a localized composite format string and formats it using the active culture.
    /// </summary>
    /// <param name="key">Resource key containing <c>{0}</c>, <c>{1}</c>, etc. placeholders.</param>
    /// <param name="args">Arguments interpolated into the localized format string.</param>
    string Format(string key, params object[] args);

    /// <summary>
    /// Returns the localized clinical display name for a <see cref="PathologyKind"/>.
    /// </summary>
    string GetPathologyName(PathologyKind kind);

    /// <summary>
    /// Builds a localized summary of a tooth's clinical status (Absent, Sound, or formatted pathology list).
    /// </summary>
    string GetToothStatusText(ToothResult tooth);

    /// <summary>
    /// Returns the localized FDI quadrant title (e.g., <c>"Q1 · Upper Right"</c>) for a tooth's FDI number.
    /// </summary>
    string GetQuadrantLabel(string fdi);

    /// <summary>
    /// Returns the full localized anatomical name of a permanent tooth from its two-digit ISO 3950 / FDI code
    /// (e.g., <c>"Permanent maxillary right first molar"</c> or <c>"Première molaire maxillaire droite permanente"</c>).
    /// </summary>
    /// <param name="fdi">Two-digit FDI tooth code (<c>11..48</c>).</param>
    string GetToothName(string fdi);

    /// <summary>
    /// Restores any previously persisted user language preference from <see cref="IAppSettingsService"/>.
    /// </summary>
    Task InitializeAsync();

    /// <summary>
    /// Switches the active UI culture, persists the choice, and notifies subscribers via <see cref="LanguageChanged"/>.
    /// </summary>
    /// <param name="languageCode">Target ISO language code (normalized to a supported code, defaulting to <c>"en"</c>).</param>
    Task SetLanguageAsync(string languageCode);
}
