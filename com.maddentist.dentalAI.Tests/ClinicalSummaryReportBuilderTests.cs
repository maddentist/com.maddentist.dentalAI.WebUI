using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="ClinicalSummaryReportBuilder"/> HTML/SVG generation,
/// odontogram 32-tooth vector layout, optional radiograph snapshot validation, findings-only filtering,
/// XSS HTML escaping of user notes/filenames, plain-text report output, and PDF filename sanitization.
/// </summary>
public sealed class ClinicalSummaryReportBuilderTests
{
    /// <summary>Shared sample application version used across clinical summary unit tests.</summary>
    private static readonly AppVersionInfo SampleVersion = new(13, 9, 100, "2026-12-31T14:00:00Z", "def5678");

    /// <summary>Minimal valid base64 PNG data URL used to test safe snapshot embedding.</summary>
    private const string SafePngDataUrl = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

    /// <summary>Creates an in-memory English <see cref="ClinicalSummaryLabels"/> instance backed by <c>Strings.resx</c>.</summary>
    private static ClinicalSummaryLabels CreateEnglishLabels()
    {
        var l = new LocalizationService(new StubAppSettingsService());
        l.SetLanguageAsync("en").GetAwaiter().GetResult();
        return ClinicalSummaryLabels.FromLocalization(l);
    }

    /// <summary>Creates a representative tooth chart covering Sound, Caries, Deep Caries, clinician edits, and Absent.</summary>
    private static ToothResult[] CreateSampleTeeth() =>
    [
        new("16", "Sound", IsPresent: true, IsSound: true, ToothScore: 0.96f,
            X1: 100, Y1: 80, X2: 180, Y2: 240,
            Polygon: [new(100, 80), new(180, 80), new(180, 240), new(100, 240)],
            Pathologies: [], IsModified: false),
        new("46", "Deep Caries, Periapical Lesion", IsPresent: true, IsSound: false, ToothScore: 0.92f,
            X1: 200, Y1: 300, X2: 290, Y2: 470,
            Polygon: [new(200, 300), new(290, 300), new(290, 470)],
            Pathologies:
            [
                new(PathologyKind.DeepCaries, "Deep Caries", 0.89f, IsManual: false),
                new(PathologyKind.PeriapicalLesion, "Periapical Lesion", 1.0f, IsManual: true)
            ],
            IsModified: true),
        new("18", "Absent", IsPresent: false, IsSound: false, ToothScore: 0f,
            X1: 0, Y1: 0, X2: 0, Y2: 0,
            Polygon: [], Pathologies: [], IsModified: false)
    ];

    /// <summary>
    /// Verifies that <see cref="ClinicalSummaryReportBuilder.BuildPrintHtmlFragment"/> embeds the vector
    /// 4-quadrant odontogram SVG, annotated radiograph overlay, findings table, clinician note, and disclaimer.
    /// </summary>
    [Fact]
    public void BuildPrintHtmlFragment_IncludesOdontogramRadiographTableAndDisclaimer()
    {
        var labels = CreateEnglishLabels();
        var input = new ClinicalSummaryInput(
            Teeth: CreateSampleTeeth(),
            AppVersion: SampleVersion,
            RadiographFileName: "train_104.png",
            ImageHash: "87dd5401f3eca93e04171d48",
            ImageWidth: 2000,
            ImageHeight: 1000,
            RadiographDataUrl: SafePngDataUrl,
            GeneratedAtLocal: new DateTimeOffset(2026, 12, 31, 14, 15, 0, TimeSpan.Zero));

        var html = ClinicalSummaryReportBuilder.BuildPrintHtmlFragment(
            input,
            new ClinicalSummaryOptions(IncludeRadiograph: true, IncludeAllTeeth: true, ClinicianNote: "Check #46 periapical area."),
            labels);

        Assert.Contains("DentalAI", html, StringComparison.Ordinal);
        Assert.Contains("v13.09.0100", html, StringComparison.Ordinal);
        Assert.Contains("cs-odontogram-svg", html, StringComparison.Ordinal);
        Assert.Contains("cs-radiograph-overlay", html, StringComparison.Ordinal);
        Assert.Contains(SafePngDataUrl, html, StringComparison.Ordinal);
        Assert.Contains("Check #46 periapical area.", html, StringComparison.Ordinal);
        Assert.Contains("SHA-256: 87dd5401f3ec", html, StringComparison.Ordinal);
        Assert.Contains("Clinical &amp; Regulatory Disclaimer", html, StringComparison.Ordinal);
        Assert.Contains("Permanent maxillary right first molar", html, StringComparison.Ordinal);
        Assert.Contains("Permanent mandibular right first molar", html, StringComparison.Ordinal);
        Assert.Contains("cs-col-tooth", html, StringComparison.Ordinal);
        Assert.Contains("Mathieu A. Derbanne", html, StringComparison.Ordinal);
        Assert.Contains("not a certified medical device", html, StringComparison.OrdinalIgnoreCase);
        // Verify zero unresolved .resx key placeholders leak into the rendered HTML.
        Assert.DoesNotContain("About_", html, StringComparison.Ordinal);
        Assert.DoesNotContain("SummaryReport_", html, StringComparison.Ordinal);
        // Verify odontogram appears before the annotated radiograph (Page 1), and findings table starts on Page 2.
        var odontogramIdx = html.IndexOf("<div class=\"cs-odontogram-card\">", StringComparison.Ordinal);
        var radiographIdx = html.IndexOf("<div class=\"cs-radiograph-frame\">", StringComparison.Ordinal);
        var pageTwoTableIdx = html.IndexOf("<div class=\"cs-page cs-page-two cs-page-break-before\">", StringComparison.Ordinal);
        Assert.True(odontogramIdx > 0 && radiographIdx > odontogramIdx, "Annotated radiograph must appear below the odontogram.");
        Assert.True(pageTwoTableIdx > radiographIdx, "Findings table must begin on page 2 after the radiograph.");
        // Multi-pathology badge (+1) appears on tooth 46 inside the vector odontogram SVG.
        Assert.Contains(">+1<", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that enabling both annotated and unannotated radiographs activates compact Page-1
    /// dual-radiograph sizing, places the unannotated X-ray directly under the annotated one before
    /// the Page-2 findings table, and renders SVG overlays only on the annotated radiograph.
    /// </summary>
    [Fact]
    public void BuildPrintHtmlFragment_DualRadiographsOrderAndCompactPageOneLayout()
    {
        var labels = CreateEnglishLabels();
        var input = new ClinicalSummaryInput(
            Teeth: CreateSampleTeeth(),
            AppVersion: SampleVersion,
            ImageWidth: 2712,
            ImageHeight: 1316,
            RadiographDataUrl: SafePngDataUrl);

        var html = ClinicalSummaryReportBuilder.BuildPrintHtmlFragment(
            input,
            new ClinicalSummaryOptions(IncludeRadiograph: true, IncludeUnannotatedRadiograph: true, IncludeAllTeeth: true),
            labels);

        Assert.Contains("class=\"cs-sheet cs-dual-xrays\"", html, StringComparison.Ordinal);

        var odontogramIdx = html.IndexOf("<div class=\"cs-odontogram-card\">", StringComparison.Ordinal);
        var annotatedIdx = html.IndexOf("cs-radiograph-annotated", StringComparison.Ordinal);
        var unannotatedIdx = html.IndexOf("cs-radiograph-unannotated", StringComparison.Ordinal);
        var pageTwoIdx = html.IndexOf("<div class=\"cs-page cs-page-two cs-page-break-before\">", StringComparison.Ordinal);

        Assert.True(odontogramIdx > 0 && annotatedIdx > odontogramIdx, "Annotated radiograph must appear below the odontogram.");
        Assert.True(unannotatedIdx > annotatedIdx, "Unannotated radiograph must appear directly below the annotated radiograph.");
        Assert.True(pageTwoIdx > unannotatedIdx, "Findings table must start on Page 2 after both radiographs.");

        // Only the annotated radiograph carries the vector SVG overlay; the unannotated section must remain unobstructed.
        var unannotatedSlice = html[unannotatedIdx..pageTwoIdx];
        Assert.Contains(SafePngDataUrl, unannotatedSlice, StringComparison.Ordinal);
        Assert.DoesNotContain("cs-radiograph-overlay", unannotatedSlice, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that optional ephemeral patient identification renders cleanly on Page 1, Page 2, and
    /// plain-text output (with proper HTML escaping), and that a full 32-tooth chart uses full-page-height
    /// Page-2 table filling plus the dedicated 2 cm spacer above the disclaimer.
    /// </summary>
    [Fact]
    public void BuildPrintHtmlFragment_IncludesEscapedPatientIdentificationAndPageTwoFullHeightSpacer()
    {
        var labels = CreateEnglishLabels();
        var all32 = new List<ToothResult>(32);
        foreach (var q in new[] { 1, 2, 3, 4 })
        {
            for (var n = 1; n <= 8; n++)
            {
                all32.Add(new($"{q}{n}", "Sound", true, true, 0.95f, 10, 10, 50, 100, [new(10, 10), new(50, 10), new(50, 100)], []));
            }
        }

        var patient = new PatientIdentification(
            FamilyName: "dupont <Test>",
            FirstName: "jEAN-lUC marie",
            DateOfBirth: "1985-04-12",
            IdentificationNumber: "PAT-2026-0042");

        var input = new ClinicalSummaryInput(all32, SampleVersion, "opg.png", ImageWidth: 2000, ImageHeight: 1000, RadiographDataUrl: SafePngDataUrl);
        var options = new ClinicalSummaryOptions(IncludeRadiograph: true, IncludeAllTeeth: true, Patient: patient);

        var html = ClinicalSummaryReportBuilder.BuildPrintHtmlFragment(input, options, labels);
        var text = ClinicalSummaryReportBuilder.BuildPlainTextSummary(input, options, labels);

        // Patient identification appears on Page 1 card, Page 2 strip, and plain-text summary:
        // family name strictly UPPERCASE (HTML-escaped), first name Pascal-cased.
        Assert.Contains("cs-patient-card", html, StringComparison.Ordinal);
        Assert.Contains("cs-patient-strip", html, StringComparison.Ordinal);
        Assert.Contains("DUPONT &lt;TEST&gt;", html, StringComparison.Ordinal);
        Assert.Contains("Jean-Luc Marie", html, StringComparison.Ordinal);
        Assert.Contains("Jean-Luc Marie", text, StringComparison.Ordinal);
        Assert.Contains("1985-04-12", html, StringComparison.Ordinal);
        Assert.Contains("PAT-2026-0042", html, StringComparison.Ordinal);
        Assert.Contains("PAT-2026-0042", text, StringComparison.Ordinal);

        // Verify clockwise odontogram ordering in the findings table: 18..11 -> 21..28 -> 38..31 -> 41..48.
        var expectedOrder = new[]
        {
            "18", "17", "16", "15", "14", "13", "12", "11",
            "21", "22", "23", "24", "25", "26", "27", "28",
            "38", "37", "36", "35", "34", "33", "32", "31",
            "41", "42", "43", "44", "45", "46", "47", "48"
        };
        var tableStart = html.IndexOf("<tbody>", StringComparison.Ordinal);
        Assert.True(tableStart > 0);
        var prevIdx = tableStart;
        foreach (var fdi in expectedOrder)
        {
            var idx = html.IndexOf($"<strong>{fdi}</strong>", prevIdx, StringComparison.Ordinal);
            Assert.True(idx > prevIdx, $"Expected FDI {fdi} in clockwise order inside findings table.");
            prevIdx = idx;
        }

        // Full 32-tooth chart uses full-height Page-2 table fill + explicit 20 mm (2 cm) spacer before disclaimer.
        Assert.Contains("cs-findings-fill", html, StringComparison.Ordinal);
        Assert.Contains("cs-table-fill", html, StringComparison.Ordinal);
        Assert.Contains("cs-page-two-spacer is-fixed-2cm", html, StringComparison.Ordinal);
        Assert.Contains("height: 20mm;", html, StringComparison.Ordinal);

        // Omitting patient identification leaves no patient card or strip in the rendered document.
        var anonymousHtml = ClinicalSummaryReportBuilder.BuildPrintHtmlFragment(input, new ClinicalSummaryOptions(), labels);
        Assert.DoesNotContain("<section class=\"cs-patient-card", anonymousHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("<div class=\"cs-patient-strip\">", anonymousHtml, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that French localization resolves every disclaimer, copyright, quadrant, and heading key
    /// without leaving any raw resource key placeholders in either HTML or plain-text output.
    /// </summary>
    [Fact]
    public async Task BuildPrintHtmlFragment_FrenchLocalizationResolvesAllKeysCleanly()
    {
        var l = new LocalizationService(new StubAppSettingsService());
        try
        {
            await l.SetLanguageAsync("fr");
            var labels = ClinicalSummaryLabels.FromLocalization(l);
            var input = new ClinicalSummaryInput(
                Teeth: CreateSampleTeeth(),
                AppVersion: SampleVersion,
                RadiographFileName: "panoramique.png",
                ImageWidth: 2000,
                ImageHeight: 1000,
                RadiographDataUrl: SafePngDataUrl);

            var html = ClinicalSummaryReportBuilder.BuildPrintHtmlFragment(input, new ClinicalSummaryOptions(), labels);
            var text = ClinicalSummaryReportBuilder.BuildPlainTextSummary(input, new ClinicalSummaryOptions(), labels);

            var decodedHtml = System.Net.WebUtility.HtmlDecode(html);
            Assert.Contains("Mathieu A. Derbanne", decodedHtml, StringComparison.Ordinal);
            Assert.Contains("dispositif médical certifié", decodedHtml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("dispositif médical certifié", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Première molaire maxillaire droite permanente", decodedHtml, StringComparison.Ordinal);
            Assert.Contains("Première molaire mandibulaire droite permanente", text, StringComparison.Ordinal);
            Assert.DoesNotContain("ToothName_", html, StringComparison.Ordinal);
            Assert.DoesNotContain("About_", html, StringComparison.Ordinal);
            Assert.DoesNotContain("SummaryReport_", html, StringComparison.Ordinal);
            Assert.DoesNotContain("About_", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SummaryReport_", text, StringComparison.Ordinal);
        }
        finally
        {
            await l.SetLanguageAsync("en");
        }
    }

    /// <summary>
    /// Verifies that disabling <see cref="ClinicalSummaryOptions.IncludeAllTeeth"/> filters the findings
    /// table to pathological/modified teeth only, and disabling <see cref="ClinicalSummaryOptions.IncludeRadiograph"/>
    /// omits the image section.
    /// </summary>
    [Fact]
    public void BuildPrintHtmlFragment_RespectsFindingsOnlyAndRadiographToggle()
    {
        var labels = CreateEnglishLabels();
        var input = new ClinicalSummaryInput(
            Teeth: CreateSampleTeeth(),
            AppVersion: SampleVersion,
            ImageWidth: 2000,
            ImageHeight: 1000,
            RadiographDataUrl: SafePngDataUrl);

        var html = ClinicalSummaryReportBuilder.BuildPrintHtmlFragment(
            input,
            new ClinicalSummaryOptions(IncludeRadiograph: false, IncludeAllTeeth: false),
            labels);

        Assert.DoesNotContain("<div class=\"cs-radiograph-frame\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain(SafePngDataUrl, html, StringComparison.Ordinal);
        Assert.Contains("<strong>46</strong>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<strong>16</strong>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<strong>18</strong>", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that untrusted text in filenames, clinician notes, and non-image snapshot URLs is safely
    /// HTML-escaped or rejected so generated print markup cannot be injected with scripts.
    /// </summary>
    [Fact]
    public void BuildPrintHtmlFragment_EscapesUntrustedInputsAndRejectsUnsafeImageUrls()
    {
        var labels = CreateEnglishLabels();
        var input = new ClinicalSummaryInput(
            Teeth: CreateSampleTeeth(),
            AppVersion: SampleVersion,
            RadiographFileName: "<script>alert(1)</script>.png",
            RadiographDataUrl: "javascript:alert(1)");

        var html = ClinicalSummaryReportBuilder.BuildPrintHtmlFragment(
            input,
            new ClinicalSummaryOptions(IncludeRadiograph: true, IncludeAllTeeth: true, ClinicianNote: "<b>Injected</b>"),
            labels);

        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:alert", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b>Injected</b>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;Injected&lt;/b&gt;", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that <see cref="ClinicalSummaryReportBuilder.BuildOdontogramSvg"/> renders all 32 permanent FDI numbers.
    /// </summary>
    [Fact]
    public void BuildOdontogramSvg_RendersAll32PermanentFdiTeeth()
    {
        var labels = CreateEnglishLabels();
        var svg = ClinicalSummaryReportBuilder.BuildOdontogramSvg(CreateSampleTeeth(), labels);

        foreach (var q in new[] { 1, 2, 3, 4 })
        {
            for (var n = 1; n <= 8; n++)
            {
                Assert.Contains($">{q}{n}<", svg, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Verifies plain-text summary formatting and sanitized <c>.pdf</c> suggested filenames.
    /// </summary>
    [Fact]
    public void BuildPlainTextSummaryAndFileName_ProduceCleanStructuredOutput()
    {
        var labels = CreateEnglishLabels();
        var ts = new DateTimeOffset(2026, 12, 31, 14, 30, 0, TimeSpan.Zero);
        var input = new ClinicalSummaryInput(
            Teeth: CreateSampleTeeth(),
            AppVersion: SampleVersion,
            RadiographFileName: "patient scan #1.png",
            GeneratedAtLocal: ts);

        var text = ClinicalSummaryReportBuilder.BuildPlainTextSummary(
            input,
            new ClinicalSummaryOptions(IncludeAllTeeth: false, ClinicianNote: "Follow-up in 2 weeks."),
            labels);

        Assert.Contains("DentalAI v13.09.0100", text, StringComparison.Ordinal);
        Assert.Contains("FDI 46", text, StringComparison.Ordinal);
        Assert.DoesNotContain("FDI 16", text, StringComparison.Ordinal);
        Assert.Contains("Follow-up in 2 weeks.", text, StringComparison.Ordinal);
        Assert.Contains(labels.DisclaimerHeading, text, StringComparison.Ordinal);

        Assert.Equal("patient_scan__1_clinical_summary.pdf", ClinicalSummaryReportBuilder.BuildSuggestedPdfFileName("patient scan #1.png", ts));
        Assert.Equal("dentalai_clinical_summary_20261231_1430.pdf", ClinicalSummaryReportBuilder.BuildSuggestedPdfFileName(null, ts));
    }

    /// <summary>In-memory <see cref="IAppSettingsService"/> stub for isolated localization testing.</summary>
    private sealed class StubAppSettingsService : IAppSettingsService
    {
        /// <inheritdoc />
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);

        /// <inheritdoc />
        public Task SetAsync(string key, string value) => Task.CompletedTask;
    }
}
