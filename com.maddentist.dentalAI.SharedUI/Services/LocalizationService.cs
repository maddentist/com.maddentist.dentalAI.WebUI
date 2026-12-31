using System.Globalization;
using System.Resources;
using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Runtime localization service backed by compiled <c>.resx</c> satellite assemblies
/// (<c>Resources/Strings.resx</c> for neutral English and <c>Resources/Strings.&lt;lang&gt;.resx</c>
/// for localized cultures). Supports instant zero-reload language switching and persists the user's
/// preference via <see cref="IAppSettingsService"/>.
/// </summary>
public sealed class LocalizationService : ILocalizationService
{
    /// <summary>Preference key used to persist the user's selected ISO language code.</summary>
    private const string LanguageSettingKey = "dentalai-language";

    /// <summary>
    /// Strongly bound .NET <see cref="ResourceManager"/> targeting the embedded <c>Strings.resx</c>
    /// base resource table inside <c>com.maddentist.dentalAI.SharedUI</c>.
    /// </summary>
    private static readonly ResourceManager ResourceManager =
        new("com.maddentist.dentalAI.SharedUI.Resources.Strings", typeof(LocalizationService).Assembly);

    /// <summary>
    /// Registered UI languages. To add a new language, add <c>Resources/Strings.&lt;code&gt;.resx</c>
    /// and append its <see cref="LanguageOption"/> entry here.
    /// </summary>
    private static readonly IReadOnlyList<LanguageOption> Languages =
    [
        new("en", "EN", "English"),
        new("fr", "FR", "Français")
    ];

    /// <summary>Fast case-insensitive lookup set of supported two-letter ISO language codes.</summary>
    private static readonly HashSet<string> SupportedCodes =
        new(Languages.Select(l => l.Code), StringComparer.OrdinalIgnoreCase);

    /// <summary>Cross-platform settings store used to persist the chosen UI language across sessions.</summary>
    private readonly IAppSettingsService _settings;

    /// <summary>Active <see cref="CultureInfo"/> passed to <see cref="ResourceManager"/> and formatting calls.</summary>
    private CultureInfo _currentCulture;

    /// <summary>Guard flag preventing repeated async initialization reads from settings storage.</summary>
    private bool _initialized;

    /// <summary>
    /// Initializes the service with the host OS/browser UI culture (falling back to English if unsupported).
    /// </summary>
    /// <param name="settings">Platform settings service used to load/save the language choice.</param>
    public LocalizationService(IAppSettingsService settings)
    {
        _settings = settings;
        CurrentLanguage = DetectSystemLanguage();
        _currentCulture = ApplyCulture(CurrentLanguage);
    }

    /// <inheritdoc />
    public string CurrentLanguage { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<LanguageOption> SupportedLanguages => Languages;

    /// <inheritdoc />
    public event Action? LanguageChanged;

    /// <inheritdoc />
    public string this[string key] =>
        ResourceManager.GetString(key, _currentCulture) ?? key;

    /// <inheritdoc />
    public string Format(string key, params object[] args) =>
        string.Format(_currentCulture, this[key], args);

    /// <inheritdoc />
    public string GetPathologyName(PathologyKind kind) => kind switch
    {
        PathologyKind.Caries => this["Pathology_Caries"],
        PathologyKind.DeepCaries => this["Pathology_DeepCaries"],
        PathologyKind.PeriapicalLesion => this["Pathology_PeriapicalLesion"],
        PathologyKind.Impacted => this["Pathology_Impacted"],
        _ => kind.ToString()
    };

    /// <inheritdoc />
    public string GetToothStatusText(ToothResult tooth)
    {
        if (!tooth.IsPresent) return this["Status_Absent"];
        if (tooth.IsSound || tooth.Pathologies.Count == 0) return this["Status_Sound"];

        // Manual pathologies display "(Manual)" instead of an AI confidence percentage.
        return string.Join(", ", tooth.Pathologies.Select(p =>
            p.IsManual
                ? $"{GetPathologyName(p.Kind)} ({this["Editor_ManualShort"]})"
                : $"{GetPathologyName(p.Kind)} ({p.Score.ToString("P0", _currentCulture)})"));
    }

    /// <inheritdoc />
    public string GetQuadrantLabel(string fdi) => fdi.Length > 0 ? fdi[0] switch
    {
        '1' => this["Quadrant_Q1UpperRight"],
        '2' => this["Quadrant_Q2UpperLeft"],
        '3' => this["Quadrant_Q3LowerLeft"],
        '4' => this["Quadrant_Q4LowerRight"],
        _ => string.Empty
    } : string.Empty;

    /// <inheritdoc />
    public string GetToothName(string fdi)
    {
        if (string.IsNullOrWhiteSpace(fdi) || fdi.Length != 2)
        {
            return Format("ToothName_Fallback", fdi ?? string.Empty);
        }

        var (archKey, sideKey) = fdi[0] switch
        {
            '1' => ("ToothName_ArchMaxillary", "ToothName_SideRight"),
            '2' => ("ToothName_ArchMaxillary", "ToothName_SideLeft"),
            '3' => ("ToothName_ArchMandibular", "ToothName_SideLeft"),
            '4' => ("ToothName_ArchMandibular", "ToothName_SideRight"),
            _ => (null, null)
        };

        var typeKey = fdi[1] switch
        {
            '1' => "ToothName_Type1",
            '2' => "ToothName_Type2",
            '3' => "ToothName_Type3",
            '4' => "ToothName_Type4",
            '5' => "ToothName_Type5",
            '6' => "ToothName_Type6",
            '7' => "ToothName_Type7",
            '8' => "ToothName_Type8",
            _ => null
        };

        if (archKey is null || sideKey is null || typeKey is null)
        {
            return Format("ToothName_Fallback", fdi);
        }

        return Format("ToothName_Pattern", this[typeKey], this[archKey], this[sideKey]);
    }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;

        // Read the saved preference asynchronously (required on WebAssembly where localStorage is JS-backed).
        var saved = await _settings.GetAsync(LanguageSettingKey);
        if (!string.IsNullOrWhiteSpace(saved))
        {
            var normalized = NormalizeLanguage(saved);
            if (!string.Equals(CurrentLanguage, normalized, StringComparison.OrdinalIgnoreCase))
            {
                CurrentLanguage = normalized;
                _currentCulture = ApplyCulture(normalized);
                LanguageChanged?.Invoke();
            }
        }
    }

    /// <inheritdoc />
    public async Task SetLanguageAsync(string languageCode)
    {
        var normalized = NormalizeLanguage(languageCode);
        if (string.Equals(CurrentLanguage, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Apply the new culture across current and default threads, persist it, and trigger UI re-render.
        CurrentLanguage = normalized;
        _currentCulture = ApplyCulture(normalized);
        await _settings.SetAsync(LanguageSettingKey, normalized);
        LanguageChanged?.Invoke();
    }

    /// <summary>
    /// Detects the initial UI language from the host environment's <see cref="CultureInfo.CurrentUICulture"/>,
    /// defaulting to English (<c>"en"</c>) when the system language is not yet translated.
    /// </summary>
    private static string DetectSystemLanguage()
    {
        var iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return SupportedCodes.Contains(iso) ? iso.ToLowerInvariant() : "en";
    }

    /// <summary>
    /// Normalizes a culture identifier (e.g., <c>"fr-FR"</c> or <c>"FR"</c>) into a supported two-letter code.
    /// </summary>
    private static string NormalizeLanguage(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "en";
        var shortCode = code.Split('-', '_')[0].ToLowerInvariant();
        return SupportedCodes.Contains(shortCode) ? shortCode : "en";
    }

    /// <summary>
    /// Updates thread-level and default .NET cultures so number, percentage, and date formatting
    /// (such as <c>ToString("P0")</c> and <c>ToString("g")</c>) match the selected UI language.
    /// </summary>
    private static CultureInfo ApplyCulture(string languageCode)
    {
        try
        {
            var culture = new CultureInfo(languageCode);
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return culture;
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}
