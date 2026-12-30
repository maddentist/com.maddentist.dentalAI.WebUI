using System.Globalization;
using System.Resources;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="LocalizationService"/> live EN/FR culture switching,
/// clinical formatting, and 100% resource key parity between English and French satellite assemblies.
/// </summary>
public sealed class LocalizationAndResxTests
{
    /// <summary>In-memory test double for <see cref="IAppSettingsService"/> avoiding browser/OS persistence.</summary>
    private sealed class InMemorySettingsService : IAppSettingsService
    {
        /// <summary>Backing dictionary storing persisted setting key/value pairs in memory.</summary>
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        /// <inheritdoc />
        public Task<string?> GetAsync(string key) => Task.FromResult(_values.TryGetValue(key, out var v) ? v : null);

        /// <inheritdoc />
        public Task SetAsync(string key, string value)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Guards against localization drift by asserting that the compiled neutral English <c>Strings.resx</c>
    /// and French <c>Strings.fr.resx</c> satellite resource sets contain the exact same set of keys.
    /// </summary>
    [Fact]
    public void ResxResourceSets_HaveIdenticalKeysAcrossEnglishAndFrench()
    {
        var rm = new ResourceManager("com.maddentist.dentalAI.SharedUI.Resources.Strings", typeof(LocalizationService).Assembly);

        var enSet = rm.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false);
        var frSet = rm.GetResourceSet(new CultureInfo("fr"), createIfNotExists: true, tryParents: false);

        Assert.NotNull(enSet);
        Assert.NotNull(frSet);

        var enKeys = enSet!.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToHashSet(StringComparer.Ordinal);
        var frKeys = frSet!.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(enKeys);
        Assert.Equal(enKeys, frKeys);
    }

    /// <summary>
    /// Verifies live EN/FR culture switching via <see cref="LocalizationService.SetLanguageAsync"/>,
    /// localized pathology terminology, and "(Manual)" / "(Manuel)" formatting for clinician edits.
    /// </summary>
    [Fact]
    public async Task SetLanguageAsync_SwitchesBetweenEnglishAndFrenchAndFormatsManualPathologies()
    {
        var settings = new InMemorySettingsService();
        var loc = new LocalizationService(settings);

        await loc.SetLanguageAsync("en");
        Assert.Equal("Analyze Radiograph", loc["Home_AnalyzeRadiograph"]);
        Assert.Equal("Periapical Lesion", loc.GetPathologyName(PathologyKind.PeriapicalLesion));

        var manualTooth = new ToothResult(
            "46", "Deep Caries", true, false, 1f, 0, 0, 0, 0, [],
            [new(PathologyKind.DeepCaries, "Deep Caries", 1f, IsManual: true)]);
        Assert.Equal("Deep Caries (Manual)", loc.GetToothStatusText(manualTooth));

        await loc.SetLanguageAsync("fr");
        Assert.Equal("Analyser la radio", loc["Home_AnalyzeRadiograph"]);
        Assert.Equal("Lésion périapicale", loc.GetPathologyName(PathologyKind.PeriapicalLesion));
        Assert.Equal("Carie profonde (Manuel)", loc.GetToothStatusText(manualTooth));
    }
}
