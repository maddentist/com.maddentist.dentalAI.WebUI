using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

public sealed record LanguageOption(string Code, string ShortLabel, string NativeName);

public interface ILocalizationService
{
    string CurrentLanguage { get; }

    IReadOnlyList<LanguageOption> SupportedLanguages { get; }

    event Action? LanguageChanged;

    string this[string key] { get; }

    string Format(string key, params object[] args);

    string GetPathologyName(PathologyKind kind);

    string GetToothStatusText(ToothResult tooth);

    string GetQuadrantLabel(string fdi);

    Task InitializeAsync();

    Task SetLanguageAsync(string languageCode);
}
