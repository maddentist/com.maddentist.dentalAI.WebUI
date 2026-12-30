using System.Globalization;
using System.Resources;
using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed class LocalizationService : ILocalizationService
{
    private const string LanguageSettingKey = "dentalai-language";

    private static readonly ResourceManager ResourceManager =
        new("com.maddentist.dentalAI.SharedUI.Resources.Strings", typeof(LocalizationService).Assembly);

    private static readonly IReadOnlyList<LanguageOption> Languages =
    [
        new("en", "EN", "English"),
        new("fr", "FR", "Français")
    ];

    private static readonly HashSet<string> SupportedCodes =
        new(Languages.Select(l => l.Code), StringComparer.OrdinalIgnoreCase);

    private readonly IAppSettingsService _settings;
    private CultureInfo _currentCulture;
    private bool _initialized;

    public LocalizationService(IAppSettingsService settings)
    {
        _settings = settings;
        CurrentLanguage = DetectSystemLanguage();
        _currentCulture = ApplyCulture(CurrentLanguage);
    }

    public string CurrentLanguage { get; private set; }

    public IReadOnlyList<LanguageOption> SupportedLanguages => Languages;

    public event Action? LanguageChanged;

    public string this[string key] =>
        ResourceManager.GetString(key, _currentCulture) ?? key;

    public string Format(string key, params object[] args) =>
        string.Format(_currentCulture, this[key], args);

    public string GetPathologyName(PathologyKind kind) => kind switch
    {
        PathologyKind.Caries => this["Pathology_Caries"],
        PathologyKind.DeepCaries => this["Pathology_DeepCaries"],
        PathologyKind.PeriapicalLesion => this["Pathology_PeriapicalLesion"],
        PathologyKind.Impacted => this["Pathology_Impacted"],
        _ => kind.ToString()
    };

    public string GetToothStatusText(ToothResult tooth)
    {
        if (!tooth.IsPresent) return this["Status_Absent"];
        if (tooth.IsSound || tooth.Pathologies.Count == 0) return this["Status_Sound"];
        return string.Join(", ", tooth.Pathologies.Select(p =>
            p.IsManual
                ? $"{GetPathologyName(p.Kind)} ({this["Editor_ManualShort"]})"
                : $"{GetPathologyName(p.Kind)} ({p.Score.ToString("P0", _currentCulture)})"));
    }

    public string GetQuadrantLabel(string fdi) => fdi.Length > 0 ? fdi[0] switch
    {
        '1' => this["Quadrant_Q1UpperRight"],
        '2' => this["Quadrant_Q2UpperLeft"],
        '3' => this["Quadrant_Q3LowerLeft"],
        '4' => this["Quadrant_Q4LowerRight"],
        _ => string.Empty
    } : string.Empty;

    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;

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

    public async Task SetLanguageAsync(string languageCode)
    {
        var normalized = NormalizeLanguage(languageCode);
        if (string.Equals(CurrentLanguage, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CurrentLanguage = normalized;
        _currentCulture = ApplyCulture(normalized);
        await _settings.SetAsync(LanguageSettingKey, normalized);
        LanguageChanged?.Invoke();
    }

    private static string DetectSystemLanguage()
    {
        var iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return SupportedCodes.Contains(iso) ? iso.ToLowerInvariant() : "en";
    }

    private static string NormalizeLanguage(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "en";
        var shortCode = code.Split('-', '_')[0].ToLowerInvariant();
        return SupportedCodes.Contains(shortCode) ? shortCode : "en";
    }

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
