namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Immutable metadata descriptor for an open-source or dataset license displayed in DentalAI's
/// Notice, Authorship &amp; Attributions dialog.
/// </summary>
/// <param name="SpdxId">Canonical SPDX license identifier (e.g., <c>"Apache-2.0"</c>, <c>"MIT"</c>).</param>
/// <param name="ShortLabel">Concise pill label rendered next to attribution entries.</param>
/// <param name="FullName">Official full legal title of the license.</param>
/// <param name="OfficialPageUrl">Authoritative human-readable license webpage.</param>
/// <param name="RawTextUrl">CORS-friendly official SPDX plain-text URL used to fetch the verbatim license text on demand.</param>
/// <param name="SummaryResourceKey">Localization key in <c>Strings.resx</c> providing a concise offline fallback summary.</param>
/// <param name="HighlightRestriction">
/// <c>true</c> for licenses with stronger copyleft or non-commercial obligations (<c>CC BY-NC-SA 4.0</c>, <c>AGPL-3.0</c>).
/// </param>
public sealed record LicenseDefinition(
    string SpdxId,
    string ShortLabel,
    string FullName,
    string OfficialPageUrl,
    string RawTextUrl,
    string SummaryResourceKey,
    bool HighlightRestriction = false);

/// <summary>
/// Immutable descriptor for a third-party open-source framework, library, or asset listed
/// in DentalAI's attributions view.
/// </summary>
/// <param name="Name">Proper name of the framework, library, or asset.</param>
/// <param name="LicenseSpdxId">SPDX identifier resolving into <see cref="AttributionCatalog.Licenses"/>.</param>
/// <param name="DescriptionResourceKey">Localization key in <c>Strings.resx</c> describing the dependency's role.</param>
/// <param name="ProjectUrl">Official homepage or source repository URL for the dependency.</param>
public sealed record SoftwareAttributionEntry(
    string Name,
    string LicenseSpdxId,
    string DescriptionResourceKey,
    string ProjectUrl);

/// <summary>
/// Centralized, pure catalog of all licenses, scientific dataset/paper links, and third-party
/// open-source attributions used by DentalAI.
/// </summary>
public static class AttributionCatalog
{
    /// <summary>SPDX identifier for DentalAI's own Apache License 2.0 source code license.</summary>
    public const string Apache2SpdxId = "Apache-2.0";

    /// <summary>SPDX identifier for the DENTEX dataset's non-commercial Creative Commons license.</summary>
    public const string CcByNcSa4SpdxId = "CC-BY-NC-SA-4.0";

    /// <summary>Official Hugging Face dataset page for the DENTEX panoramic radiograph benchmark.</summary>
    public const string DentexDatasetUrl = "https://huggingface.co/datasets/ibrahimhamamci/DENTEX";

    /// <summary>Official arXiv preprint page for the DENTEX 2023 1st-place two-stage solution (sjtu-seiee-426).</summary>
    public const string DentexWinnerPaperUrl = "https://arxiv.org/abs/2308.14161";

    /// <summary>Official GitHub repository for DentalAI's UI &amp; inference application.</summary>
    public const string DentalAiRepoUrl = "https://github.com/maddentist/com.maddentist.dentalAI.WebUI";

    /// <summary>Direct link to the latest published GitHub Release (per-user WinUI 3 offline desktop installers).</summary>
    public const string LatestGitHubReleaseUrl = "https://github.com/maddentist/com.maddentist.dentalAI.WebUI/releases/latest";

    /// <summary>Author's Buy Me a Coffee support page for voluntary project and AI compute funding.</summary>
    public const string BuyMeACoffeeUrl = "https://www.buymeacoffee.com/maddentist";

    /// <summary>
    /// Privacy-preserving Cloudflare Worker endpoint that checks a salted one-way HMAC-SHA256 hash
    /// of a supporter's email once on demand without storing or logging the raw email address.
    /// </summary>
    public const string SupporterVerifyEndpointUrl = "https://dentalai-sponsor.maddentist.workers.dev/verify";

    /// <summary>
    /// Lookup dictionary mapping SPDX identifiers to their <see cref="LicenseDefinition"/> metadata
    /// (official webpage, CORS-enabled SPDX raw plain-text URL, and localized offline summary key).
    /// </summary>
    public static IReadOnlyDictionary<string, LicenseDefinition> Licenses { get; } =
        new Dictionary<string, LicenseDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            [Apache2SpdxId] = new(
                SpdxId: Apache2SpdxId,
                ShortLabel: "Apache-2.0",
                FullName: "Apache License, Version 2.0",
                OfficialPageUrl: "https://www.apache.org/licenses/LICENSE-2.0",
                RawTextUrl: "https://raw.githubusercontent.com/spdx/license-list-data/main/text/Apache-2.0.txt",
                SummaryResourceKey: "About_LicenseFallbackApache2"),

            [CcByNcSa4SpdxId] = new(
                SpdxId: CcByNcSa4SpdxId,
                ShortLabel: "CC BY-NC-SA 4.0",
                FullName: "Creative Commons Attribution-NonCommercial-ShareAlike 4.0 International",
                OfficialPageUrl: "https://creativecommons.org/licenses/by-nc-sa/4.0/",
                RawTextUrl: "https://raw.githubusercontent.com/spdx/license-list-data/main/text/CC-BY-NC-SA-4.0.txt",
                SummaryResourceKey: "About_LicenseFallbackCcByNcSa4",
                HighlightRestriction: true),

            ["MIT"] = new(
                SpdxId: "MIT",
                ShortLabel: "MIT",
                FullName: "MIT License",
                OfficialPageUrl: "https://opensource.org/license/mit",
                RawTextUrl: "https://raw.githubusercontent.com/spdx/license-list-data/main/text/MIT.txt",
                SummaryResourceKey: "About_LicenseFallbackMit"),

            ["AGPL-3.0"] = new(
                SpdxId: "AGPL-3.0",
                ShortLabel: "AGPL-3.0",
                FullName: "GNU Affero General Public License v3.0",
                OfficialPageUrl: "https://www.gnu.org/licenses/agpl-3.0.en.html",
                RawTextUrl: "https://raw.githubusercontent.com/spdx/license-list-data/main/text/AGPL-3.0-only.txt",
                SummaryResourceKey: "About_LicenseFallbackAgpl3",
                HighlightRestriction: true),

            ["BSD-3-Clause"] = new(
                SpdxId: "BSD-3-Clause",
                ShortLabel: "BSD-3-Clause",
                FullName: "BSD 3-Clause \"New\" or \"Revised\" License",
                OfficialPageUrl: "https://opensource.org/license/bsd-3-clause",
                RawTextUrl: "https://raw.githubusercontent.com/spdx/license-list-data/main/text/BSD-3-Clause.txt",
                SummaryResourceKey: "About_LicenseFallbackBsd3")
        };

    /// <summary>
    /// Ordered catalog of third-party open-source frameworks, runtimes, ML toolkits, and font/UI assets
    /// used across DentalAI's client application and training pipeline.
    /// </summary>
    public static IReadOnlyList<SoftwareAttributionEntry> SoftwareAttributions { get; } =
    [
        new(".NET 11, Blazor, .NET MAUI & WinUI 3", "MIT", "About_DepDotNetDesc", "https://dotnet.microsoft.com/"),
        new("ONNX Runtime Web", "MIT", "About_DepOnnxDesc", "https://onnxruntime.ai/"),
        new("Tesseract.js", Apache2SpdxId, "About_DepTesseractDesc", "https://tesseract.projectnaptha.com/"),
        new("Ultralytics YOLO11", "AGPL-3.0", "About_DepUltralyticsDesc", "https://github.com/ultralytics/ultralytics"),
        new("PyTorch & TorchVision", "BSD-3-Clause", "About_DepPyTorchDesc", "https://pytorch.org/"),
        new("OpenCV", Apache2SpdxId, "About_DepOpenCvDesc", "https://opencv.org/"),
        new("Bootstrap", "MIT", "About_DepBootstrapDesc", "https://getbootstrap.com/"),
        new("Roboto & Material Symbols Rounded", Apache2SpdxId, "About_DepGoogleFontsDesc", "https://fonts.google.com/")
    ];

    /// <summary>
    /// Retrieves the <see cref="LicenseDefinition"/> matching <paramref name="spdxId"/>, or <c>null</c> if unknown.
    /// </summary>
    /// <param name="spdxId">SPDX license identifier to look up.</param>
    /// <returns>The matching <see cref="LicenseDefinition"/>, or <c>null</c>.</returns>
    public static LicenseDefinition? FindLicense(string? spdxId) =>
        !string.IsNullOrWhiteSpace(spdxId) && Licenses.TryGetValue(spdxId.Trim(), out var def) ? def : null;
}
